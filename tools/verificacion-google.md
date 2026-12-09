# Verificación de Google para el permiso del calendario

Mientras Google no verifique la app, quien conecte el calendario con una cuenta que no
sea de Ayalon verá «Google no ha verificado esta app». Además, el máximo es de 100 personas.
Las cuentas de ayalon-invest.com no ven el aviso. Drive solo (`drive.file`) no necesita
verificación.

Ya está hecho en Google Cloud (proyecto `grabadora-reuniones`):

- Marca: nombre, web, política de privacidad y dominio `jacobcovadlo.github.io`.
- Público: externo y en producción.
- Acceso a los datos: `drive.file` (no sensible) y `calendar.events.readonly`
  (sensible), con la justificación en inglés.

Lo que falta es el vídeo y enviar la solicitud.

## 1. Grabar el vídeo (2–3 minutos)

Requisitos de Google:

- La pantalla de consentimiento tiene que salir **en inglés**: en la página de
  permisos de Google, abajo a la izquierda, cambia el idioma a «English (United States)».
- Se tiene que ver la **barra de direcciones** del navegador con la dirección completa,
  que incluye el `client_id`.
- Se tiene que ver **cómo se usa el calendario** dentro de la app.
- No hace falta hablar: basta con grabar la pantalla. Si quieres, añade los textos de
  abajo como subtítulos o léelos.

Hazlo con una cuenta de Gmail de prueba, no de Ayalon, para que salga la pantalla
completa de Google. Programa en ella una reunión de prueba de aquí a unos minutos,
por ejemplo «Demo meeting with ACME».

Guion:

1. Abre la grabadora con el icono del escritorio. Pulsa **Ajustes**.
   *«This is Grabadora transcriptora reuniones online, a Windows app that records the user's own meetings and saves the transcript to their Google Drive.»*
2. Deja marcada **«Proponer el título con mi Google Calendar»** y pulsa
   **«Conectar Google»**.
   *«Calendar access is optional. The user enables it with this checkbox.»*
3. En el navegador, elige la cuenta de prueba. Pasa por el aviso de app no verificada.
   En la pantalla de permisos, enseña con calma la barra de direcciones y las dos
   casillas (Drive y calendario). Marca las dos y pulsa **Continue**.
   *«The app requests drive.file and calendar.events.readonly. Here is the consent screen with the client ID in the address bar.»*
4. Vuelve a la app: debajo de la casilla pone «Conectado (Drive y calendario)».
   Pulsa **Guardar**.
5. Pulsa `Ctrl+Alt+R` para empezar a grabar. Se abre la ventanita del título con
   las reuniones del calendario y «Demo meeting with ACME» ya puesta.
   *«When a recording starts, the app reads the user's events for today and the next 24 hours, read-only, and suggests the meeting in progress as the title. The user can pick another one.»*
6. Haz clic en otra reunión de la lista y luego vuelve a elegir la primera. Pulsa
   **Guardar** y para la grabación con `Ctrl+Alt+R`.
7. Abre Google Drive, carpeta «Reuniones», y enseña el Google Doc cuyo nombre es el
   título de la reunión.
   *«Only the chosen title is used, as the name of the Google Doc. No other calendar data is stored or sent anywhere. The calendar is never modified.»*
8. (Opcional) Abre la política de privacidad:
   https://jacobcovadlo.github.io/grabadora-transcriptora-reuniones-online/privacidad.html

Sube el vídeo a YouTube como **«No listado»** y copia el enlace.

## 2. Enviar la solicitud

1. Ve a https://console.cloud.google.com/auth/scopes?project=grabadora-reuniones,
   pega el enlace de YouTube en «Vínculo de YouTube» y pulsa **Save**.
2. Ve a https://console.cloud.google.com/auth/verification?project=grabadora-reuniones
   y pulsa **«Preparar la verificación»** o **«Enviar para verificación»**.
3. Google puede pedir que verifiques que eres el dueño del dominio en Google
   Search Console (https://search.google.com/search-console), con la cuenta de Ayalon,
   añadiendo la propiedad `https://jacobcovadlo.github.io/grabadora-transcriptora-reuniones-online/`.
   El método más fácil es el archivo HTML: descárgalo, ponlo en la carpeta `docs/`
   del proyecto y súbelo a GitHub (Claude puede hacerlo).
4. Google contesta por correo a la dirección de contacto del proyecto. Suele tardar de 1 a 4
   semanas, y a veces pide cambios en el vídeo o en los textos.
