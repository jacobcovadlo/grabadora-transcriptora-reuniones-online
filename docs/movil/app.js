// Grabadora de reuniones — versión web para el móvil.
// Graba con el micrófono, transcribe con OpenRouter (clave de cada persona) y guarda un
// Google Doc en su Drive. No hay servidor: todo va del navegador a OpenRouter y a Google.
'use strict';

const CLIENTE_GOOGLE = '45204607296-s6pvdakj5hv8c0sqs48k4nksigafmatl.apps.googleusercontent.com';
const AMBITO_DRIVE = 'https://www.googleapis.com/auth/drive.file';
const AMBITO_CALENDARIO = 'https://www.googleapis.com/auth/calendar.events.readonly';
const MODELO = 'openai/whisper-large-v3';
const HZ = 16000;                 // audio que se envía: 16 kHz, mono, 16 bits
const SEGUNDOS_TROZO = 240;       // OpenRouter corta cada petición a los ~60 s de proceso
const EN_PARALELO = 3;
const UMBRAL_VOZ = 0.002;         // volumen (RMS) a partir del cual se cuenta como posible voz
const VOZ_MINIMA = 0.3;           // segundos con posible voz para enviar un trozo a transcribir
const ALUCINACION = /subt[ií]tulos? (realizados|creados|hechos) por|amara\.org|gracias por ver( el v[ií]deo)?|suscr[ií]bete|no olvides suscribirte|thanks? for watching|^\W*(m[uú]sica|aplausos|risas)\W*$/i;

const $ = id => document.getElementById(id);

// ───────────────────────── ajustes ─────────────────────────

const ajustes = Object.assign(
  { nombre: '', idioma: 'es', usarCalendario: true, hecho: false, carpetas: {} },
  JSON.parse(localStorage.getItem('grabadora.ajustes') || '{}'));
const guardarAjustes = () => localStorage.setItem('grabadora.ajustes', JSON.stringify(ajustes));
const clave = {
  leer: () => localStorage.getItem('grabadora.clave'),
  guardar: v => localStorage.setItem('grabadora.clave', v),
};

// ───────────────────────── base de datos local (IndexedDB) ─────────────────────────

const bd = new Promise((ok, mal) => {
  const r = indexedDB.open('grabadora', 1);
  r.onupgradeneeded = () => {
    r.result.createObjectStore('grabaciones', { keyPath: 'id' });
    r.result.createObjectStore('trozos', { keyPath: ['id', 'n'] });
  };
  r.onsuccess = () => ok(r.result);
  r.onerror = () => mal(r.error);
});

async function bdHacer(almacen, modo, accion) {
  const db = await bd;
  return new Promise((ok, mal) => {
    const tx = db.transaction(almacen, modo);
    const r = accion(tx.objectStore(almacen));
    tx.oncomplete = () => ok(r?.result);
    tx.onerror = () => mal(tx.error);
  });
}
const guardarGrabacion = g => bdHacer('grabaciones', 'readwrite', s => s.put(g));
const leerGrabaciones = () => bdHacer('grabaciones', 'readonly', s => s.getAll());
const guardarTrozo = t => bdHacer('trozos', 'readwrite', s => s.put(t));
const leerTrozos = id => bdHacer('trozos', 'readonly', s => s.getAll(IDBKeyRange.bound([id, 0], [id, Infinity])));
const borrarTrozos = id => bdHacer('trozos', 'readwrite', s => s.delete(IDBKeyRange.bound([id, 0], [id, Infinity])));

// ───────────────────────── Google (Drive y Calendar) ─────────────────────────

let token = JSON.parse(localStorage.getItem('grabadora.token') || 'null'); // { valor, caduca, ambitos }

function ambitosPedidos() {
  return ajustes.usarCalendario ? `${AMBITO_DRIVE} ${AMBITO_CALENDARIO}` : AMBITO_DRIVE;
}

/** Pide un permiso a Google. Hay que llamarla desde un toque (abre una ventana de Google). */
function pedirToken(elegirCuenta) {
  return new Promise((ok, mal) => {
    if (!window.google?.accounts?.oauth2) return mal(new Error('No se pudo cargar Google. ¿Hay conexión?'));
    const cliente = google.accounts.oauth2.initTokenClient({
      client_id: CLIENTE_GOOGLE,
      scope: ambitosPedidos(),
      prompt: elegirCuenta ? 'select_account consent' : '',
      callback: r => {
        if (r.error) return mal(new Error(r.error_description || r.error));
        token = { valor: r.access_token, caduca: Date.now() + (r.expires_in - 60) * 1000, ambitos: r.scope || '' };
        localStorage.setItem('grabadora.token', JSON.stringify(token));
        ok(token);
      },
      error_callback: e => mal(new Error(e.type === 'popup_closed' ? 'Se cerró la ventana de Google.' : (e.message || e.type))),
    });
    cliente.requestAccessToken();
  });
}

const tokenVale = (minutos = 0) => token && token.caduca > Date.now() + minutos * 60000;
const tieneCalendario = () => !!token && token.ambitos.includes('calendar.events.readonly');
const googleConectado = () => !!localStorage.getItem('grabadora.cuenta');

async function google_(url, opciones = {}) {
  if (!tokenVale()) throw new ErrorToken();
  const r = await fetch(url, { ...opciones, headers: { ...(opciones.headers || {}), Authorization: `Bearer ${token.valor}` } });
  if (r.status === 401) { token = null; localStorage.removeItem('grabadora.token'); throw new ErrorToken(); }
  if (!r.ok) throw new Error(`Google respondió ${r.status}: ${(await r.text()).slice(0, 200)}`);
  return r.json();
}
class ErrorToken extends Error { constructor() { super('Hay que volver a conectar con Google.'); } }

async function correoGoogle() {
  const r = await google_('https://www.googleapis.com/drive/v3/about?fields=user(emailAddress)');
  return r.user?.emailAddress;
}

/** Reuniones del calendario de hoy y de las 24 h siguientes, de más a menos probable. */
async function reunionesCercanas() {
  if (!ajustes.usarCalendario || !tieneCalendario() || !tokenVale()) return [];
  const ahora = new Date();
  const hoy = new Date(ahora); hoy.setHours(0, 0, 0, 0);
  const desde = new Date(Math.min(hoy, ahora - 12 * 3600e3));
  const hasta = new Date(+ahora + 24 * 3600e3);
  const p = new URLSearchParams({
    timeMin: desde.toISOString(), timeMax: hasta.toISOString(), singleEvents: 'true', orderBy: 'startTime', maxResults: '50',
    fields: 'items(summary,status,eventType,start(dateTime),end(dateTime),attendees(self,responseStatus))',
  });
  const r = await google_(`https://www.googleapis.com/calendar/v3/calendars/primary/events?${p}`);
  const ignorar = ['workingLocation', 'outOfOffice', 'focusTime', 'birthday'];
  return (r.items || [])
    .filter(e => e.status !== 'cancelled' && e.start?.dateTime && e.end?.dateTime && !ignorar.includes(e.eventType)
      && !(e.attendees || []).some(a => a.self && a.responseStatus === 'declined'))
    .map(e => {
      const inicio = new Date(e.start.dateTime), fin = new Date(e.end.dateTime);
      return { titulo: (e.summary || '').trim() || '(Reunión sin título)', inicio, fin,
        probable: inicio - 15 * 60e3 <= ahora && ahora < fin };
    })
    .sort((a, b) => (a.probable === b.probable ? 0 : a.probable ? -1 : 1)
      || Math.min(Math.abs(a.inicio - ahora), Math.abs(a.fin - ahora)) - Math.min(Math.abs(b.inicio - ahora), Math.abs(b.fin - ahora)))
    .slice(0, 6);
}

/** La carpeta «Reuniones» del Drive (la crea si no existe), con sus datos privados de la app. */
async function carpetaReuniones() {
  const q = "mimeType='application/vnd.google-apps.folder' and name='Reuniones' and trashed=false and 'root' in parents";
  const lista = await google_(`https://www.googleapis.com/drive/v3/files?q=${encodeURIComponent(q)}&fields=files(id,appProperties)`);
  if (lista.files?.length) return lista.files[0];
  return google_('https://www.googleapis.com/drive/v3/files?fields=id,appProperties', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ name: 'Reuniones', mimeType: 'application/vnd.google-apps.folder', parents: ['root'] }),
  });
}

// Copia de la configuración en tu Google: va en datos ocultos de la carpeta «Reuniones» que solo
// ve esta app (no es un archivo visible). La clave de OpenRouter NO se copia: es una contraseña y
// se queda solo en este móvil. Al recuperar, hay que volver a pegarla.
async function guardarEnGoogle() {
  if (!tokenVale()) return;
  try {
    const carpeta = await carpetaReuniones();
    await google_(`https://www.googleapis.com/drive/v3/files/${carpeta.id}?fields=id`, {
      method: 'PATCH', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ appProperties: {
        movil_nombre: ajustes.nombre.slice(0, 80), movil_idioma: ajustes.idioma,
        movil_calendario: String(ajustes.usarCalendario), movil_clave: null,
      } }),
    });
    ajustes.copiaGoogle = true; guardarAjustes();
  } catch { /* sin copia esta vez; se reintenta en el siguiente cambio */ }
}

async function recuperarDeGoogle() {
  const p = (await carpetaReuniones()).appProperties || {};
  if (!p.movil_idioma) return false;
  ajustes.nombre = p.movil_nombre || ajustes.nombre;
  ajustes.idioma = p.movil_idioma || ajustes.idioma;
  ajustes.usarCalendario = p.movil_calendario !== 'false';
  guardarAjustes();
  return true;
}

/** Busca (o crea) Reuniones/AAAA/MM. Con drive.file solo se ven las carpetas que creó la app. */
async function carpetaDrive(fecha) {
  const partes = ['Reuniones', String(fecha.getFullYear()), String(fecha.getMonth() + 1).padStart(2, '0')];
  let padre = 'root';
  for (let i = 0; i < partes.length; i++) {
    const ruta = partes.slice(0, i + 1).join('/');
    const nombre = partes[i].replace(/'/g, "\\'");
    const q = `mimeType='application/vnd.google-apps.folder' and name='${nombre}' and trashed=false and '${padre}' in parents`;
    const lista = await google_(`https://www.googleapis.com/drive/v3/files?q=${encodeURIComponent(q)}&fields=files(id)`);
    if (lista.files?.length) { padre = lista.files[0].id; }
    else {
      const nueva = await google_('https://www.googleapis.com/drive/v3/files?fields=id', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ name: partes[i], mimeType: 'application/vnd.google-apps.folder', parents: [padre] }),
      });
      padre = nueva.id;
    }
    ajustes.carpetas[ruta] = padre;
  }
  guardarAjustes();
  return padre;
}

async function subirDoc(nombre, html, fecha) {
  const carpeta = await carpetaDrive(fecha);
  const limite = 'limite' + Math.random().toString(36).slice(2);
  const cuerpo = `--${limite}\r\nContent-Type: application/json; charset=UTF-8\r\n\r\n` +
    JSON.stringify({ name: nombre, mimeType: 'application/vnd.google-apps.document', parents: [carpeta] }) +
    `\r\n--${limite}\r\nContent-Type: text/html; charset=UTF-8\r\n\r\n${html}\r\n--${limite}--`;
  return google_('https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart&fields=id,webViewLink', {
    method: 'POST', headers: { 'Content-Type': `multipart/related; boundary=${limite}` }, body: cuerpo,
  });
}

// ───────────────────────── OpenRouter ─────────────────────────

async function comprobarClave(v) {
  v = v.trim();
  if (!v.startsWith('sk-or-')) return [false, 'Eso no parece una clave de OpenRouter: empiezan por «sk-or-».'];
  try {
    const r = await fetch('https://openrouter.ai/api/v1/credits', { headers: { Authorization: `Bearer ${v}` } });
    if (r.status === 401 || r.status === 403) return [false, 'OpenRouter dice que esa clave no es válida. Cópiala otra vez completa.'];
    if (!r.ok) return [true, 'Clave guardada (no se pudo consultar el saldo ahora mismo).'];
    const d = (await r.json()).data || {};
    const saldo = (d.total_credits || 0) - (d.total_usage || 0);
    return saldo <= 0.01
      ? [true, 'Clave correcta, pero no tienes saldo. Añade algo de saldo en OpenRouter.']
      : [true, `Clave correcta. Saldo: ${saldo.toFixed(2)} $ (≈ ${Math.round(saldo / 0.03)} horas de reuniones).`];
  } catch { return [false, 'No se pudo contactar con OpenRouter. ¿Hay conexión a internet?']; }
}

class ErrorDefinitivo extends Error {}

async function transcribirTrozo(wav) {
  const base64 = await new Promise(ok => {
    const lector = new FileReader();
    lector.onload = () => ok(lector.result.split(',')[1]);
    lector.readAsDataURL(wav);
  });
  let conTiempos = true, ultimo = '';
  for (let intento = 0; intento < 5; intento++) {
    const cuerpo = { model: MODELO, input_audio: { data: base64, format: 'wav' }, temperature: 0,
      provider: { zdr: true, data_collection: 'deny' } };
    if (conTiempos) { cuerpo.response_format = 'verbose_json'; cuerpo.timestamp_granularities = ['segment']; }
    if (ajustes.idioma !== 'auto') cuerpo.language = ajustes.idioma;
    try {
      const r = await fetch('https://openrouter.ai/api/v1/audio/transcriptions', {
        method: 'POST',
        headers: { Authorization: `Bearer ${clave.leer()}`, 'Content-Type': 'application/json', 'X-Title': 'Grabadora de reuniones (móvil)' },
        body: JSON.stringify(cuerpo),
      });
      const texto = await r.text();
      if (r.ok) return interpretar(JSON.parse(texto));
      ultimo = `HTTP ${r.status}: ${texto.slice(0, 200)}`;
      if (r.status === 400 && texto.includes('verbose_json') && conTiempos) { conTiempos = false; intento--; continue; }
      if (r.status === 401) throw new ErrorDefinitivo('La clave de OpenRouter no es válida. Revísala en ⚙️.');
      if (r.status === 402) throw new ErrorDefinitivo('No queda saldo en OpenRouter. Recarga en openrouter.ai.');
      if ([400, 403, 404].includes(r.status)) throw new ErrorDefinitivo(`OpenRouter rechazó la petición: ${texto.slice(0, 200)}`);
    } catch (e) {
      if (e instanceof ErrorDefinitivo) throw e;
      ultimo = 'Sin conexión';
    }
    await new Promise(ok => setTimeout(ok, 2000 * 2 ** intento));
  }
  throw new Error(ultimo);
}

function interpretar(r) {
  const segmentos = [];
  for (const s of r.segments || []) {
    if (s.no_speech_prob > 0.6 && s.avg_logprob < -1) continue;
    const t = (s.text || '').trim();
    if (t) segmentos.push({ inicio: s.start || 0, texto: t });
  }
  if (!segmentos.length && !(r.segments || []).length && (r.text || '').trim()) segmentos.push({ inicio: 0, texto: r.text.trim() });
  return { segmentos: segmentos.filter(s => !ALUCINACION.test(s.texto)), coste: r.usage?.cost || 0, idioma: r.language };
}

// ───────────────────────── grabación ─────────────────────────

const PROCESADOR_AUDIO = `
class Captura extends AudioWorkletProcessor {
  process(entradas) { const c = entradas[0] && entradas[0][0]; if (c) this.port.postMessage(c.slice(0)); return true; }
}
registerProcessor('captura', Captura);`;

let grabacion = null; // { g, contexto, flujo, nodo, muestras: Int16Array[], cuenta, n, conVoz, inicio, reloj, bloqueo }

async function empezar() {
  const flujo = await navigator.mediaDevices.getUserMedia({
    audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true, channelCount: 1 },
  });
  const contexto = new (window.AudioContext || window.webkitAudioContext)();
  await contexto.resume();
  const url = URL.createObjectURL(new Blob([PROCESADOR_AUDIO], { type: 'application/javascript' }));
  await contexto.audioWorklet.addModule(url);
  const fuente = contexto.createMediaStreamSource(flujo);
  const nodo = new AudioWorkletNode(contexto, 'captura');
  const silencio = contexto.createGain(); silencio.gain.value = 0;
  fuente.connect(nodo); nodo.connect(silencio); silencio.connect(contexto.destination);

  const inicio = new Date();
  const g = { id: inicio.toISOString().replace(/\D/g, '').slice(0, 14), inicio: inicio.toISOString(), titulo: $('titulo').value.trim(),
    estado: 'grabando', trozos: 0, segundos: 0, resultados: {} };
  await guardarGrabacion(g);

  grabacion = { g, contexto, flujo, nodo, muestras: [], cuenta: 0, n: 0, conVoz: 0, inicio, sobra: new Float32Array(0), frac: 0, nivel: 0 };
  const razon = contexto.sampleRate / HZ;
  nodo.port.onmessage = ({ data }) => {
    // Pasa a 16 kHz promediando (con lo que sobró del bloque anterior) y guarda en 16 bits.
    const entrada = new Float32Array(grabacion.sobra.length + data.length);
    entrada.set(grabacion.sobra); entrada.set(data, grabacion.sobra.length);
    const n = Math.floor((entrada.length - grabacion.frac) / razon);
    const salida = new Int16Array(n);
    let suma = 0;
    for (let i = 0; i < n; i++) {
      const a = Math.floor(grabacion.frac + i * razon), b = Math.floor(grabacion.frac + (i + 1) * razon);
      let m = 0;
      for (let j = a; j < b; j++) m += entrada[j];
      const v = Math.max(-1, Math.min(1, m / Math.max(1, b - a)));
      salida[i] = v * 32767; suma += v * v;
    }
    const usado = grabacion.frac + n * razon;
    grabacion.sobra = entrada.slice(Math.floor(usado));
    grabacion.frac = usado - Math.floor(usado);
    const rms = Math.sqrt(suma / Math.max(1, salida.length));
    grabacion.nivel = Math.max(rms, grabacion.nivel * 0.9);
    if (rms > UMBRAL_VOZ) grabacion.conVoz += salida.length;
    grabacion.pico = Math.max(grabacion.pico || 0, rms);
    grabacion.muestras.push(salida); grabacion.cuenta += salida.length;
    if (grabacion.cuenta >= HZ * SEGUNDOS_TROZO) cerrarTrozo();
  };

  try { grabacion.bloqueo = await navigator.wakeLock?.request('screen'); } catch { /* sin bloqueo de pantalla */ }
  grabacion.reloj = setInterval(pintarGrabando, 250);
  pintarGrabando();
}

function cerrarTrozo() {
  const r = grabacion;
  if (!r.cuenta) return;
  const pcm = new Int16Array(r.cuenta);
  let o = 0; for (const m of r.muestras) { pcm.set(m, o); o += m.length; }
  const trozo = { id: r.g.id, n: r.n, segundos: r.cuenta / HZ, voz: r.conVoz / HZ, wav: wavDe(pcm) };
  r.muestras = []; r.cuenta = 0; r.conVoz = 0; r.n++;
  r.g.trozos = r.n; r.g.segundos += trozo.segundos;
  r.g.voz = (r.g.voz || 0) + trozo.voz; r.g.pico = Math.max(r.g.pico || 0, r.pico || 0);
  guardarTrozo(trozo).then(() => guardarGrabacion(r.g));
}

async function parar() {
  const r = grabacion;
  cerrarTrozo();
  clearInterval(r.reloj);
  r.nodo.port.onmessage = null;
  r.flujo.getTracks().forEach(t => t.stop());
  r.contexto.close();
  r.bloqueo?.release?.();
  r.g.fin = new Date().toISOString();
  r.g.titulo = $('titulo').value.trim() || r.g.titulo;
  r.g.estado = 'pendiente';
  grabacion = null;
  await guardarGrabacion(r.g);
  pintarParado();
  procesarPendientes();
}

function wavDe(pcm) {
  const cab = new DataView(new ArrayBuffer(44));
  const txt = (o, s) => [...s].forEach((c, i) => cab.setUint8(o + i, c.charCodeAt(0)));
  txt(0, 'RIFF'); cab.setUint32(4, 36 + pcm.length * 2, true); txt(8, 'WAVE'); txt(12, 'fmt ');
  cab.setUint32(16, 16, true); cab.setUint16(20, 1, true); cab.setUint16(22, 1, true);
  cab.setUint32(24, HZ, true); cab.setUint32(28, HZ * 2, true); cab.setUint16(32, 2, true); cab.setUint16(34, 16, true);
  txt(36, 'data'); cab.setUint32(40, pcm.length * 2, true);
  return new Blob([cab, pcm.buffer], { type: 'audio/wav' });
}

// ───────────────────────── transcribir y subir ─────────────────────────

let procesando = false;

async function procesarPendientes() {
  if (procesando) return;
  procesando = true;
  try {
    const lista = (await leerGrabaciones()).filter(g => g.estado === 'pendiente' || g.estado === 'error');
    for (const g of lista.sort((a, b) => a.id.localeCompare(b.id))) await procesar(g);
  } finally { procesando = false; pintarHistorial(); }
}

async function procesar(g) {
  try {
    const trozos = (await leerTrozos(g.id)).sort((a, b) => a.n - b.n);
    const faltan = trozos.filter(t => !g.resultados[t.n]);
    let hechos = trozos.length - faltan.length;
    aviso(`Transcribiendo «${tituloDe(g)}»… ${hechos}/${trozos.length}`);
    const cola = [...faltan];
    await Promise.all(Array.from({ length: EN_PARALELO }, async () => {
      while (cola.length) {
        const t = cola.shift();
        g.resultados[t.n] = t.voz < VOZ_MINIMA && !g.forzar ? { segmentos: [], coste: 0, sinVoz: true } : await transcribirTrozo(t.wav);
        await guardarGrabacion(g);
        aviso(`Transcribiendo «${tituloDe(g)}»… ${++hechos}/${trozos.length}`);
      }
    }));

    aviso(`Guardando «${tituloDe(g)}» en Drive…`);
    let desfase = 0, coste = 0, idioma = '';
    const lineas = [];
    for (const t of trozos) {
      const res = g.resultados[t.n];
      for (const s of res.segmentos) lineas.push({ inicio: desfase + s.inicio, texto: s.texto });
      coste += res.coste || 0; idioma ||= res.idioma || '';
      desfase += t.segundos;
    }
    const doc = await subirDoc(nombreDoc(g), htmlDoc(g, quitarRepetidas(lineas), idioma), new Date(g.inicio));
    Object.assign(g, { estado: 'hecho', url: doc.webViewLink, coste, error: null });
    if (!ajustes.copiaGoogle) await guardarEnGoogle();
    await guardarGrabacion(g);
    aviso(`Listo: «${tituloDe(g)}» está en tu Drive.`);
  } catch (e) {
    g.estado = 'error';
    g.error = e instanceof ErrorToken ? 'token' : e.message;
    await guardarGrabacion(g);
    aviso(e instanceof ErrorToken ? 'Falta volver a conectar con Google para guardar en Drive.' : `No se pudo terminar: ${e.message}`, true);
  }
  pintarHistorial();
}

function quitarRepetidas(lineas) {
  return lineas.filter((l, i) => i === 0 || l.texto !== lineas[i - 1].texto);
}

const tituloDe = g => (g.titulo || '').trim() || 'Reunión sin título';
const dos = n => String(n).padStart(2, '0');
const mmss = s => { s = Math.floor(s); const h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60;
  return h ? `${h}:${dos(m)}:${dos(s % 60)}` : `${dos(m)}:${dos(s % 60)}`; };
const hhmm = d => `${dos(d.getHours())}:${dos(d.getMinutes())}`;

function nombreDoc(g) {
  const d = new Date(g.inicio);
  return `${d.getFullYear()}-${dos(d.getMonth() + 1)}-${dos(d.getDate())} ${dos(d.getHours())}${dos(d.getMinutes())} - ${tituloDe(g).replace(/[\/\\:*?"<>|]/g, '-')}`;
}

function htmlDoc(g, lineas, idioma) {
  const e = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  const ini = new Date(g.inicio), fin = new Date(g.fin || g.inicio);
  const fila = (c, v) => `<p style="margin:0"><b>${e(c)}:</b> ${e(v)}</p>`;
  const minutos = Math.max(1, Math.round(g.segundos / 60));
  let h = `<html><head><meta charset="utf-8"></head><body style="font-family:Arial"><h1>${e(tituloDe(g))}</h1>` +
    fila('Fecha', ini.toLocaleDateString('es-ES', { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' })) +
    fila('Inicio', hhmm(ini)) + fila('Fin', hhmm(fin)) +
    fila('Duración', minutos >= 60 ? `${Math.floor(minutos / 60)} h ${minutos % 60} min` : `${minutos} min`) +
    fila('Origen', `Móvil (micrófono de ${ajustes.nombre || 'quien graba'}; todas las voces juntas)`) +
    fila('Idioma', idioma || '—') + fila('Transcripción', `${MODELO} vía OpenRouter`) + '<hr><h2>Transcripción</h2>';
  if (!lineas.length) h += '<p><i>No se ha detectado voz en la grabación.</i></p>';
  // Une frases seguidas en párrafos de ~1 minuto para que se lea mejor.
  for (let i = 0; i < lineas.length;) {
    const primera = lineas[i], textos = [primera.texto];
    let j = i + 1;
    while (j < lineas.length && lineas[j].inicio - primera.inicio < 60) textos.push(lineas[j++].texto);
    h += `<p><span style="color:#888">[${mmss(primera.inicio)}]</span> ${e(textos.join(' '))}</p>`;
    i = j;
  }
  return h + '</body></html>';
}

/** Une los trozos en un solo WAV para descargarlo. */
async function descargarAudio(g) {
  const trozos = (await leerTrozos(g.id)).sort((a, b) => a.n - b.n);
  const datos = await Promise.all(trozos.map(t => t.wav.slice(44).arrayBuffer()));
  const total = datos.reduce((s, d) => s + d.byteLength, 0);
  const pcm = new Int16Array(total / 2);
  let o = 0; for (const d of datos) { pcm.set(new Int16Array(d), o); o += d.byteLength / 2; }
  const a = document.createElement('a');
  a.href = URL.createObjectURL(wavDe(pcm));
  a.download = `${nombreDoc(g)}.wav`;
  a.click();
}

// ───────────────────────── pantalla ─────────────────────────

function aviso(texto, error = false) {
  $('estadoProceso').textContent = texto;
  $('estadoProceso').className = error ? 'mal' : 'suave';
}

function estado(el, texto, ok) { $(el).textContent = texto; $(el).className = ok ? 'ok' : 'mal'; }

function pintarGrabando() {
  if (!grabacion) return;
  const s = (Date.now() - grabacion.inicio) / 1000;
  $('reloj').textContent = mmss(s);
  $('nivel').firstElementChild.style.width = `${Math.min(100, grabacion.nivel * 400)}%`;
}

function pintarParado() {
  $('grabar').textContent = '● Empezar a grabar';
  $('grabar').classList.remove('activo');
  $('enCurso').classList.add('oculto');
  $('titulo').value = '';
  $('reuniones').innerHTML = '';
}

async function pintarReuniones() {
  const caja = $('reuniones');
  if (!ajustes.usarCalendario || !tieneCalendario()) { caja.innerHTML = ''; return; }
  caja.innerHTML = '<p class="suave">Buscando tus reuniones en Google Calendar…</p>';
  let lista = [];
  try { lista = await reunionesCercanas(); } catch { /* sin calendario ahora */ }
  if (!lista.length) { caja.innerHTML = '<p class="suave">No hay reuniones en tu calendario hoy ni en las próximas 24 horas.</p>'; return; }
  caja.innerHTML = `<p class="suave">${lista[0].probable ? 'Reuniones de tu calendario (toca la que estás grabando):'
    : 'Ahora no tienes ninguna reunión. Las más cercanas (toca para usar su nombre):'}</p>`;
  const hoy = new Date(); hoy.setHours(0, 0, 0, 0);
  for (const r of lista) {
    const b = document.createElement('button');
    b.className = 'reunion';
    const dia = (r.inicio - hoy) / 864e5;
    const prefijo = dia >= 1 && dia < 2 ? 'mañana ' : dia < 0 ? 'ayer ' : '';
    b.innerHTML = `<span></span><small>${prefijo}${hhmm(r.inicio)}–${hhmm(r.fin)}</small>`;
    b.firstChild.textContent = r.titulo;
    b.onclick = () => {
      $('titulo').value = r.titulo;
      if (grabacion) { grabacion.g.titulo = r.titulo; guardarGrabacion(grabacion.g); }
      caja.querySelectorAll('.reunion').forEach(x => x.classList.toggle('elegida', x === b));
    };
    caja.append(b);
    if (r === lista[0] && r.probable && !$('titulo').value) b.onclick();
  }
}

async function pintarHistorial() {
  const lista = (await leerGrabaciones()).filter(g => g.estado !== 'grabando').sort((a, b) => b.id.localeCompare(a.id)).slice(0, 20);
  const ul = $('historial');
  ul.innerHTML = '';
  if (!lista.length) { ul.innerHTML = '<li class="suave">Aún no hay grabaciones.</li>'; return; }
  for (const g of lista) {
    const li = document.createElement('li');
    const d = new Date(g.inicio);
    const voz = g.voz === undefined ? '' : ` · voz ${Math.round(g.voz)} s (nivel ${Math.round((g.pico || 0) * 1000)})`;
    li.innerHTML = `<b></b><br><span class="suave">${d.toLocaleDateString('es-ES')} ${hhmm(d)} · ${mmss(g.segundos)}${voz}</span> `;
    li.firstChild.textContent = tituloDe(g);
    const enlace = (texto, accion) => { const a = document.createElement('a'); a.href = '#'; a.textContent = texto;
      a.onclick = ev => { ev.preventDefault(); accion(); }; li.append(' · ', a); };
    if (g.estado === 'hecho') { const a = document.createElement('a'); a.href = g.url; a.target = '_blank'; a.textContent = 'Abrir el Doc'; li.append(' ', a); }
    else if (g.estado === 'error') {
      li.append(Object.assign(document.createElement('span'), { className: 'mal', textContent: g.error === 'token' ? ' Falta conectar Google.' : ` Error: ${g.error}` }));
      enlace('Reintentar', async () => { if (g.error === 'token' || !tokenVale(10)) await pedirToken(false).catch(e => aviso(e.message, true)); procesarPendientes(); });
    } else li.append(Object.assign(document.createElement('span'), { className: 'suave', textContent: ' Pendiente…' }));
    if (g.trozos && !g.audioBorrado) {
      if (g.estado === 'hecho') enlace('Volver a transcribir', async () => {
        if (!confirm('Se volverá a transcribir el audio y se creará un Google Doc nuevo. ¿Seguir?')) return;
        if (!tokenVale(10)) await pedirToken(false).catch(e => aviso(e.message, true));
        Object.assign(g, { estado: 'pendiente', resultados: {}, url: null, forzar: true });
        await guardarGrabacion(g); procesarPendientes();
      });
      enlace('Descargar audio', () => descargarAudio(g));
      enlace('Borrar audio', async () => {
        if (!confirm('¿Borrar el audio de esta grabación del móvil? El Google Doc no se borra.')) return;
        await borrarTrozos(g.id); g.audioBorrado = true; await guardarGrabacion(g); pintarHistorial();
      });
    }
    ul.append(li);
  }
}

function mostrar(pantalla) {
  $('config').classList.toggle('oculto', pantalla !== 'config');
  $('app').classList.toggle('oculto', pantalla !== 'app');
  $('botonAjustes').classList.toggle('oculto', pantalla !== 'app');
  if (pantalla === 'config') {
    $('nombre').value = ajustes.nombre;
    $('idioma').value = ajustes.idioma;
    $('usarCalendario').checked = ajustes.usarCalendario;
    if (clave.leer()) estado('estadoClave', 'Clave guardada. Pega otra solo si quieres cambiarla.', true);
    const cuenta = localStorage.getItem('grabadora.cuenta');
    if (cuenta) estado('estadoGoogle', `Conectado como ${cuenta}.`, true);
  }
}

// ───────────────────────── eventos ─────────────────────────

$('comprobar').onclick = async () => {
  $('comprobar').disabled = true;
  estado('estadoClave', 'Comprobando…', true);
  const [vale, mensaje] = await comprobarClave($('clave').value);
  if (vale) { clave.guardar($('clave').value.trim()); $('clave').value = ''; }
  estado('estadoClave', mensaje, vale);
  $('comprobar').disabled = false;
};

$('usarCalendario').onchange = () => { ajustes.usarCalendario = $('usarCalendario').checked; guardarAjustes(); };

$('recuperar').onclick = async () => {
  try {
    estado('estadoRecuperar', 'Completa el permiso en la ventana de Google…', true);
    await pedirToken(true);
    localStorage.setItem('grabadora.cuenta', (await correoGoogle()) || 'tu cuenta de Google');
    const habia = await recuperarDeGoogle();
    mostrar('config');
    if (clave.leer()) { ajustes.hecho = true; guardarAjustes(); mostrar('app'); pintarHistorial(); return; }
    estado('estadoRecuperar', habia
      ? 'Recuperado tu nombre, idioma y Google. Solo falta pegar tu clave de OpenRouter (paso 2) y pulsar «Terminar».'
      : 'Google conectado, pero no había nada guardado. Rellena el nombre y la clave de abajo (solo esta vez).', true);
    $('clave').scrollIntoView({ behavior: 'smooth', block: 'center' });
  } catch (e) { estado('estadoRecuperar', `No se pudo: ${e.message}`, false); }
};

$('conectar').onclick = async () => {
  try {
    estado('estadoGoogle', 'Completa el permiso en la ventana de Google…', true);
    await pedirToken(true);
    const correo = await correoGoogle();
    localStorage.setItem('grabadora.cuenta', correo || 'tu cuenta de Google');
    let texto = `Conectado como ${correo}.`;
    if (ajustes.usarCalendario) texto += tieneCalendario() ? ' El calendario también.' : ' El calendario no (no se marcó su casilla); el título lo pondrás tú.';
    estado('estadoGoogle', texto, true);
  } catch (e) { estado('estadoGoogle', `No se pudo conectar: ${e.message}`, false); }
};

$('terminar').onclick = () => {
  ajustes.nombre = $('nombre').value.trim();
  ajustes.idioma = $('idioma').value;
  if (!clave.leer()) return estado('estadoConfig', 'Falta comprobar la clave de OpenRouter (paso 2).', false);
  if (!googleConectado()) return estado('estadoConfig', 'Falta conectar con Google (paso 3).', false);
  ajustes.hecho = true;
  guardarAjustes();
  guardarEnGoogle();
  mostrar('app');
  pintarHistorial();
};

$('botonAjustes').onclick = () => { if (!grabacion) mostrar('config'); };

$('grabar').onclick = async () => {
  if (grabacion) return parar();
  $('grabar').disabled = true;
  try {
    // El permiso de Google dura 1 hora: se renueva ahora, que hay un toque, para poder guardar al terminar.
    if (!tokenVale(50)) await pedirToken(false).catch(() => {});
    await empezar();
    $('grabar').textContent = '■ Parar y guardar';
    $('grabar').classList.add('activo');
    $('enCurso').classList.remove('oculto');
    pintarReuniones();
  } catch (e) {
    alert(e.name === 'NotAllowedError'
      ? 'Hace falta permiso para usar el micrófono. Actívalo en los ajustes del navegador para esta página.'
      : `No se pudo empezar a grabar: ${e.message}`);
  } finally { $('grabar').disabled = false; }
};

$('titulo').oninput = () => { if (grabacion) { grabacion.g.titulo = $('titulo').value.trim(); guardarGrabacion(grabacion.g); } };

window.addEventListener('beforeunload', ev => { if (grabacion) { ev.preventDefault(); ev.returnValue = ''; } });
document.addEventListener('visibilitychange', async () => {
  if (document.visibilityState === 'visible' && grabacion) {
    grabacion.contexto.resume();
    try { grabacion.bloqueo = await navigator.wakeLock?.request('screen'); } catch { /* nada */ }
  }
});

// ───────────────────────── inicio ─────────────────────────

(async () => {
  // Grabaciones que se quedaron a medias (se cerró la página): se guarda lo que haya y pasan a la cola.
  for (const g of await leerGrabaciones())
    if (g.estado === 'grabando') {
      const trozos = await leerTrozos(g.id);
      Object.assign(g, { estado: trozos.length ? 'pendiente' : 'descartada', trozos: trozos.length,
        segundos: trozos.reduce((s, t) => s + t.segundos, 0), fin: g.fin || new Date(+new Date(g.inicio) + trozos.reduce((s, t) => s + t.segundos, 0) * 1000).toISOString() });
      await guardarGrabacion(g);
    }
  // Pide al navegador que no borre los datos de la página (ajustes, clave y audio) para liberar espacio.
  navigator.storage?.persist?.().catch(() => {});
  // En iPhone, la página abierta en Safari y la añadida a la pantalla de inicio guardan sus datos por separado.
  const iphone = /iPhone|iPad|iPod/.test(navigator.userAgent);
  const instalada = matchMedia('(display-mode: standalone)').matches || navigator.standalone;
  if (iphone && !instalada) $('avisoIphone').classList.remove('oculto');
  mostrar(ajustes.hecho ? 'app' : 'config');
  if (ajustes.hecho) {
    await pintarHistorial();
    const pendientes = (await leerGrabaciones()).some(g => g.estado === 'pendiente');
    if (pendientes) tokenVale(5) ? procesarPendientes() : aviso('Hay grabaciones pendientes: toca «Reintentar» para guardarlas en Drive.', true);
  }
  if ('serviceWorker' in navigator) navigator.serviceWorker.register('sw.js').catch(() => {});
})();
