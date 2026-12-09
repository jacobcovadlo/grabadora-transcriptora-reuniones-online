"""Fase 0: compara modelos de transcripción de OpenRouter con tus propios audios.

Uso:
    python tools/comparar_transcripcion.py reunion.m4a
    python tools/comparar_transcripcion.py reunion.m4a --modelos openai/whisper-large-v3 elevenlabs/scribe-v2
    python tools/comparar_transcripcion.py grabacion_app.wav --estereo   # izq = Yo, dcha = Otros

La clave se lee de la variable de entorno OPENROUTER_API_KEY.
Los resultados quedan en pruebas/<nombre del audio>/<modelo>.txt y un resumen.csv con el coste.
"""

from __future__ import annotations

import argparse
import base64
import csv
import io
import os
import re
import sys
import time
import wave
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass
from pathlib import Path

import av
import numpy as np
import requests

URL = "https://openrouter.ai/api/v1/audio/transcriptions"
SR = 16_000  # Hz: lo que usan los modelos de voz
MODELOS_POR_DEFECTO = [
    "openai/whisper-large-v3",
    "openai/whisper-large-v3-turbo",
    "elevenlabs/scribe-v2",
    "nvidia/nemotron-3.5-transcribe",
]
# cohere/transcribe-2 y x-ai/grok-stt-2.0 no tienen proveedor con retención cero (dic. 2026).

# Frases que Whisper se inventa en tramos sin voz (vienen de subtítulos de YouTube).
ALUCINACIONES = [
    r"subt[ií]tulos? (realizados|creados|hechos) por",
    r"amara\.org",
    r"gracias por ver( el v[ií]deo)?",
    r"suscr[ií]bete",
    r"no olvides suscribirte",
    r"thanks? for watching",
    r"^\W*(m[uú]sica|aplausos|risas)\W*$",
]
RE_ALUCINACION = re.compile("|".join(ALUCINACIONES), re.IGNORECASE)


# ---------------------------------------------------------------- audio

def leer_audio(ruta: Path) -> np.ndarray:
    """Devuelve el audio como array float32 (canales, muestras) a 16 kHz."""
    with av.open(str(ruta)) as contenedor:
        pista = contenedor.streams.audio[0]
        canales = min(pista.codec_context.channels or 1, 2)
        layout = "stereo" if canales == 2 else "mono"
        remuestreo = av.AudioResampler(format="flt", layout=layout, rate=SR)
        trozos = []
        for paquete in contenedor.decode(pista):
            for marco in remuestreo.resample(paquete):
                trozos.append(marco.to_ndarray().reshape(-1, canales).T)
        for marco in remuestreo.resample(None):
            trozos.append(marco.to_ndarray().reshape(-1, canales).T)
    return np.concatenate(trozos, axis=1).astype(np.float32)


@dataclass
class Tramo:
    """Un trozo de voz: dónde empieza en el audio original y sus muestras."""
    inicio_s: float
    muestras: np.ndarray


def tramos_con_voz(senal: np.ndarray, margen_s=0.3, hueco_max_s=1.0, min_s=0.4) -> list[Tramo]:
    """Detección de voz por energía: quita los silencios para que Whisper no invente texto."""
    marco = int(0.03 * SR)
    n = len(senal) // marco
    if n == 0:
        return []
    energia = senal[: n * marco].reshape(n, marco)
    db = 20 * np.log10(np.sqrt((energia ** 2).mean(axis=1)) + 1e-9)
    suelo = np.percentile(db, 10)
    umbral = max(suelo + 12, -50)
    voz = db > umbral

    # Une huecos cortos y añade margen a cada lado.
    hueco = int(hueco_max_s / 0.03)
    margen = int(margen_s / 0.03)
    idx = np.flatnonzero(voz)
    if len(idx) == 0:
        return []
    grupos, ini, fin = [], idx[0], idx[0]
    for i in idx[1:]:
        if i - fin <= hueco:
            fin = i
        else:
            grupos.append((ini, fin))
            ini = fin = i
    grupos.append((ini, fin))

    tramos = []
    for a, b in grupos:
        a, b = max(0, a - margen), min(n, b + 1 + margen)
        if (b - a) * 0.03 < min_s:
            continue
        tramos.append(Tramo(a * marco / SR, senal[a * marco : b * marco]))
    return tramos


@dataclass
class Trozo:
    """Lo que se manda en una petición: varios tramos pegados y cómo volver al tiempo real."""
    audio: np.ndarray
    mapa: list[tuple[float, float, float]]  # (inicio en el trozo, inicio real, duración)


def empaquetar(tramos: list[Tramo], max_s: float) -> list[Trozo]:
    """Junta tramos de voz en trozos de hasta max_s segundos, con 0,5 s de silencio entre medias."""
    pausa = np.zeros(int(0.5 * SR), dtype=np.float32)
    trozos: list[Trozo] = []
    actual: list[np.ndarray] = []
    mapa: list[tuple[float, float, float]] = []
    t = 0.0

    def cerrar():
        nonlocal actual, mapa, t
        if actual:
            trozos.append(Trozo(np.concatenate(actual), mapa))
        actual, mapa, t = [], [], 0.0

    for tramo in tramos:
        # Un tramo más largo que el máximo se parte en pedazos.
        for desde in range(0, len(tramo.muestras), int(max_s * SR)):
            pedazo = tramo.muestras[desde : desde + int(max_s * SR)]
            dur = len(pedazo) / SR
            if t + dur > max_s:
                cerrar()
            mapa.append((t, tramo.inicio_s + desde / SR, dur))
            actual += [pedazo, pausa]
            t += dur + len(pausa) / SR
    cerrar()
    return trozos


def a_tiempo_real(t: float, mapa: list[tuple[float, float, float]]) -> float:
    for ini_trozo, ini_real, dur in reversed(mapa):
        if t >= ini_trozo:
            return ini_real + min(t - ini_trozo, dur)
    return mapa[0][1] if mapa else 0.0


def a_wav(audio: np.ndarray) -> bytes:
    buf = io.BytesIO()
    with wave.open(buf, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(SR)
        w.writeframes((np.clip(audio, -1, 1) * 32767).astype(np.int16).tobytes())
    return buf.getvalue()


# ---------------------------------------------------------------- OpenRouter

def transcribir_trozo(clave: str, modelo: str, trozo: Trozo, idioma: str | None, zdr: bool) -> dict:
    cuerpo = {
        "model": modelo,
        "input_audio": {"data": base64.b64encode(a_wav(trozo.audio)).decode(), "format": "wav"},
        "response_format": "verbose_json",
        "timestamp_granularities": ["segment", "word"],
        "temperature": 0,
        "provider": {"data_collection": "deny", **({"zdr": True} if zdr else {})},
    }
    if idioma:
        cuerpo["language"] = idioma

    for intento in range(4):
        try:
            r = requests.post(URL, headers={"Authorization": f"Bearer {clave}"}, json=cuerpo, timeout=120)
        except requests.RequestException as e:
            error = str(e)
        else:
            if r.ok:
                return r.json()
            error = f"HTTP {r.status_code}: {r.text[:300]}"
            # Algunos modelos no dan tiempos por palabra: se piden solo por frase.
            if r.status_code == 400 and "word" in r.text.lower() and "word" in cuerpo.get("timestamp_granularities", []):
                cuerpo["timestamp_granularities"] = ["segment"]
                continue
            # Otros no devuelven marcas de tiempo: se pide texto plano.
            if r.status_code == 400 and "verbose_json" in r.text and cuerpo.get("response_format"):
                cuerpo.pop("response_format")
                cuerpo.pop("timestamp_granularities")
                continue
            if r.status_code in (400, 401, 402, 403, 404):
                break
        time.sleep(2 ** intento)
    raise RuntimeError(error)


def frases_desde_palabras(palabras: list[dict]) -> list[dict]:
    """Agrupa palabras en frases: corta en punto final o en pausas de más de 1 s."""
    frases, actual, inicio, fin_ant = [], [], 0.0, None
    for p in palabras:
        texto = (p.get("word") or "").strip()
        if not texto:
            continue
        ini = float(p.get("start", 0))
        if actual and fin_ant is not None and ini - fin_ant > 1.0:
            frases.append({"start": inicio, "text": " ".join(actual)})
            actual = []
        if not actual:
            inicio = ini
        actual.append(texto)
        fin_ant = float(p.get("end", ini))
        if texto[-1] in ".?!…":
            frases.append({"start": inicio, "text": " ".join(actual)})
            actual = []
    if actual:
        frases.append({"start": inicio, "text": " ".join(actual)})
    return frases


def segmentos(respuesta: dict, trozo: Trozo) -> list[tuple[float, str]]:
    """Saca (segundo real, texto) de la respuesta, venga con marcas de tiempo o sin ellas."""
    salida = []
    segs = respuesta.get("segments") or []
    palabras = respuesta.get("words") or []
    # Algunos modelos (p. ej. Scribe) dan un único bloque largo: se rehacen frases desde las palabras.
    if palabras and (len(segs) <= 1 or max(s.get("end", 0) - s.get("start", 0) for s in segs) > 20):
        segs = frases_desde_palabras(palabras)
    for s in segs:
        texto = (s.get("text") or "").strip()
        if not texto or RE_ALUCINACION.search(texto):
            continue
        if s.get("no_speech_prob", 0) > 0.6 and s.get("avg_logprob", 0) < -1:
            continue
        salida.append((a_tiempo_real(float(s.get("start", 0)), trozo.mapa), texto))
    if not segs:
        texto = (respuesta.get("text") or "").strip()
        if texto:
            salida.append((trozo.mapa[0][1], texto))
    # Quita repeticiones seguidas (otro fallo típico de Whisper).
    limpio = []
    for t, texto in salida:
        if limpio and limpio[-1][1] == texto:
            continue
        limpio.append((t, texto))
    return limpio


def mmss(s: float) -> str:
    s = int(s)
    return f"{s // 3600}:{s % 3600 // 60:02d}:{s % 60:02d}" if s >= 3600 else f"{s // 60:02d}:{s % 60:02d}"


# ---------------------------------------------------------------- principal

def main() -> int:
    p = argparse.ArgumentParser(description="Compara modelos de transcripción de OpenRouter.")
    p.add_argument("audio", type=Path)
    p.add_argument("--modelos", nargs="+", default=MODELOS_POR_DEFECTO)
    p.add_argument("--idioma", default="es", help="código ISO (es, en) o 'auto'")
    p.add_argument("--estereo", action="store_true", help="canal izquierdo = Yo, derecho = Otros")
    p.add_argument("--trozo", type=float, default=240, help="segundos de voz por petición")
    p.add_argument("--sin-zdr", action="store_true", help="permite proveedores que no garantizan cero retención")
    p.add_argument("--salida", type=Path, default=Path("pruebas"))
    a = p.parse_args()

    clave = os.environ.get("OPENROUTER_API_KEY")
    if not clave:
        print("Falta la variable de entorno OPENROUTER_API_KEY.", file=sys.stderr)
        return 1
    idioma = None if a.idioma == "auto" else a.idioma

    print(f"Leyendo {a.audio.name}…")
    audio = leer_audio(a.audio)
    duracion = audio.shape[1] / SR
    if a.estereo and audio.shape[0] == 2:
        canales = [("Yo", audio[0]), ("Otros", audio[1])]
    else:
        canales = [("", audio.mean(axis=0))]

    preparados = []
    for nombre, senal in canales:
        tramos = tramos_con_voz(senal)
        voz = sum(len(t.muestras) for t in tramos) / SR
        trozos = empaquetar(tramos, a.trozo)
        print(f"  {nombre or 'audio'}: {voz / 60:.1f} min con voz de {duracion / 60:.1f} min, {len(trozos)} peticiones")
        preparados.append((nombre, trozos))

    carpeta = a.salida / a.audio.stem
    carpeta.mkdir(parents=True, exist_ok=True)
    resumen = []

    for modelo in a.modelos:
        print(f"\n{modelo}…")
        inicio = time.time()
        lineas: list[tuple[float, str, str]] = []
        coste, errores = 0.0, []
        for nombre, trozos in preparados:
            with ThreadPoolExecutor(max_workers=4) as pool:
                futuros = [pool.submit(transcribir_trozo, clave, modelo, t, idioma, not a.sin_zdr) for t in trozos]
                for trozo, futuro in zip(trozos, futuros):
                    try:
                        r = futuro.result()
                    except RuntimeError as e:
                        errores.append(str(e))
                        continue
                    coste += float((r.get("usage") or {}).get("cost") or 0)
                    lineas += [(t, nombre, texto) for t, texto in segmentos(r, trozo)]
        lineas.sort(key=lambda x: x[0])
        segundos = time.time() - inicio

        fichero = carpeta / (modelo.replace("/", "__") + ".txt")
        with fichero.open("w", encoding="utf-8") as f:
            f.write(f"Modelo: {modelo}\nAudio: {a.audio.name} ({mmss(duracion)})\n")
            f.write(f"Coste: {coste:.4f} $ · Tiempo: {segundos:.0f} s\n")
            if errores:
                f.write(f"ERRORES ({len(errores)}): {errores[0]}\n")
            f.write("\n")
            for t, nombre, texto in lineas:
                f.write(f"[{mmss(t)}] {nombre + ': ' if nombre else ''}{texto}\n")

        estado = f"{len(errores)} errores: {errores[0][:150]}" if errores else "ok"
        print(f"  {coste:.4f} $ · {segundos:.0f} s · {estado}")
        resumen.append([modelo, f"{coste:.4f}", f"{coste / duracion * 3600:.3f}", f"{segundos:.0f}", len(errores), fichero.name])

    with (carpeta / "resumen.csv").open("w", newline="", encoding="utf-8") as f:
        w = csv.writer(f, delimiter=";")
        w.writerow(["modelo", "coste_$", "coste_$_por_hora", "tiempo_s", "errores", "fichero"])
        w.writerows(resumen)
    print(f"\nResultados en {carpeta.resolve()}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
