# Changelog

Registro de cambios de RemoteSoc (RSoc hasta 2026.12.07.1). Versionado por fecha **`AAAA.MM.DD.N`** (constante única
[`AppVersion.Current`](src/RemoteSoc.Protocol/AppVersion.cs)); el build `N` se incrementa
automáticamente en cada `build-dist.ps1`. Conforme a la sección 11 de la
[constitución](constitution/constitucion.md).

## 2026.12.30.3 — Dispositivos de confianza

### Añadido
- **Los programas solo piden usuario, contraseña y código la primera vez.** El dispositivo se recuerda, también si se reinicia el
  servidor. Los de confianza se ven y se quitan en la web, en «Usuarios» o «Mi cuenta». También dejan de valer al cerrar la
  sesión, al cambiar la contraseña o al desactivar al usuario.

### Cambiado
- **«Acerca de»** tiene las mismas tarjetas que las demás aplicaciones del catálogo, en Windows, en Android y en la web. En Android
  es una pantalla propia. La guía se abre desde Ajustes en Android, desde Novedades en la web y desde el icono junto al reloj en Windows.

## 2026.12.30.2 — Usuarios

### Añadido
- **Usuarios** en la web, para quien administra: alta, contraseña nueva, permiso de administrador, desactivar y borrar. Siempre
  queda al menos un administrador que pueda entrar. Cada persona puede cambiar su contraseña sin perder el código.
- **Los gestores de Windows y Android piden usuario, contraseña y código.** Son los mismos que en la web; la primera vez se pone
  también la aplicación de códigos. Tienen «Cerrar sesión».
- El registro del servidor apunta quién abre cada sesión, consulta una contraseña o exporta.

### Cambiado
- Los programas ya no guardan la contraseña, solo la sesión, cifrada en Windows. Caduca a las 12 horas sin uso, a los siete días o
  al reiniciar el servidor. Cambiar la contraseña, desactivar o borrar a alguien cierra sus sesiones, y corta lo que esté
  controlando desde la web.
- La cuenta de la configuración (`Api:User`) queda para publicar versiones y renovar la contraseña de `admin`. Los programas
  anteriores siguen entrando con ella mientras esté marcada la casilla «Programas sin actualizar» de «Usuarios»: marcada en los
  servidores que ya tenían `admin`, apagada en los nuevos.
- Los archivos exportados ya no llevan esa cuenta.
- Los equipos que solo se dejan controlar se registran como antes, sin usuario ni código.

## 2026.12.30.1 — Doble autenticación en la web

### Añadido
- **Código de un solo uso (TOTP, RFC 6238)** para la cuenta `admin` de la web, obligatorio. La primera entrada enseña un QR y la
  clave para la aplicación de códigos, y no se entra hasta escribir un código bueno. El secreto se guarda cifrado con la
  contraseña; cada código vale una vez, y diez fallos frenan los códigos cinco minutos, vengan de donde vengan.
- Al renovar la contraseña hay que volver a poner la aplicación de códigos: es la salida si se pierde el móvil.

## 2026.12.29.16 — Entrar en la web desde Internet y «Acerca de»

### Añadido
- **Cuenta `admin` para la web**, con contraseña al azar de 20 caracteres. La crea `install-service.ps1`,
  `RemoteSocServer.exe --new-web-password` o `POST /api/web-password` (clave de acceso y cuenta de gestión). Se enseña una vez y
  solo se guarda derivada (PBKDF2-SHA512). Al crearla, la web contesta también a Internet; `Web:LocalOnly` la deja en la red local.
- «Acerca de» (versión, contacto, idioma, privacidad, licencia y aviso legal), novedades y guía paso a paso en la web y Android;
  «Acerca de» y guía en Windows.
- Español e inglés, con su bandera, elegibles en la web y en Android.
- Ver la contraseña que se escribe, también en la web.
- `PRIVACY.md` y `THIRD-PARTY-NOTICES.md`.

### Cambiado
- Con la cuenta `admin` creada, en la web ya no entra la cuenta de gestión; los programas la siguen usando.
- Las sesiones de la web van aparte de las de los programas y se cierran al renovar la contraseña.
- Novedades y textos legales salen de un solo sitio (`src/RemoteSoc.Protocol/Textos`).

## 2026.12.29.15 — Exportar para un solo dispositivo

### Añadido
- **Exportación con cifrado asimétrico**: cada cliente tiene su par de claves y enseña solo la pública, su «código» (botón de la
  llave). La web del servidor cifra para ese código las contraseñas de los equipos y, si se pide, los datos para entrar en el
  servidor: solo ese cliente puede abrir el fichero, sin ninguna frase que compartir. La frase sigue para varios dispositivos.
- El fichero va firmado con el certificado del servidor. Si lo firma uno que el cliente no conoce, pregunta antes y enseña la huella.
- Licencia MIT, y versión, producto y empresa en las propiedades de todos los ejecutables.

### Corregido
- Dos rotaciones del registro en el mismo milisegundo ya no se pisan.

## 2026.12.29.14 — Web en el servidor y actualizaciones desde GitHub

### Añadido
- **Web de gestión** en el propio servidor (`https://<servidor>:<puerto>/`), con la cuenta de gestión: equipos conectados,
  grupos, ver la contraseña de cada equipo y exportarlas todas en un fichero cifrado con una frase. De fábrica solo contesta a la
  red local y a la VPN (`Web:Internet`), y se puede apagar (`Web:Enabled`).
- **Control desde el navegador**: imagen, ratón, teclado, portapapeles, elegir pantalla, calidad y Ctrl+Alt+Supr, sin
  instalar nada. En estas sesiones la imagen pasa descifrada por el servidor; entre dos programas sigue cifrada de extremo a extremo.
- El gestor de Windows y Android traen las contraseñas de los equipos del servidor, o las importan del fichero exportado.
- **Actualización desde GitHub**: si el servidor no tiene nada nuevo, los clientes miran la última release.
- Android: la lista de equipos se actualiza tirando de ella hacia abajo.

### Cambiado
- Los clientes solo instalan paquetes con la firma de publicación, vengan del servidor o de GitHub.
- Cada equipo da a conocer su contraseña de conexión al servidor, si comprueba su certificado. El servidor la tiene
  solo en memoria, mientras el equipo está conectado, y solo la enseña a quien entra con la cuenta de gestión.
- Si no llega imagen, el visor de Windows explica las dos causas posibles, como el de Android.

## 2026.12.29.12 — El remoto como servicio de Windows

### Corregido
- Android: con la letra grande, los botones de Ajustes salían cortados, y en modo oscuro los textos apenas se leían.
  Los cuadros son ahora propios, siguen el modo claro u oscuro y llevan los botones, con icono, fijos abajo.

### Añadido
- Android: si aún no hay servidor puesto, la aplicación recoge `remotesoc-config.json` de su carpeta al abrirse y lo borra.
- Cada equipo tiene su propia contraseña de conexión: si no hay ninguna puesta, el programa crea una al azar, que se ve en
  Ajustes. El gestor y Android la piden la primera vez, la guardan por equipo y la vuelven a pedir si deja de valer.
- El remoto se puede instalar como servicio de Windows: el equipo se ve y se maneja sin que nadie haya iniciado sesión,
  incluidas la pantalla de inicio, la de bloqueo y los avisos de permisos. Se instala desde el menú del icono o con
  `RemoteSocRemoto.exe --install-service`, y se quita desde las aplicaciones de Windows.
- Ctrl+Alt+Supr desde el visor de Windows y el de Android (también Ctrl+Alt+Fin); solo tiene efecto en equipos con el servicio.

## 2026.12.29.9 — Teclado en Android, túneles, configuración en la nube y versiones firmadas

### Añadido
- **Túneles** al estilo de SSH: un puerto de este equipo sale por otro equipo (o por el servidor) y llega a cualquier
  dispositivo de su red, sin VPN ni adaptadores. Apagados de fábrica en cada equipo; quedan guardados y se rehacen solos.
- **El servidor presta su red** (`Gateway` en su configuración, apagado de fábrica), con su propia contraseña y un
  registro de a dónde va cada conexión (`logs/Tuneles.log`).
- **Configuración en la nube**: en el Google Drive o el OneDrive del usuario, cifrada con su frase antes de salir.
- **Publicación firmada**: `publish-update.ps1` sube la versión al servidor en marcha; clientes y servidor se
  actualizan solos y el servidor rechaza lo que no lleve la firma.

- **Teclado en Android**: sale solo al tocar una casilla de texto del equipo remoto y se esconde al salir de ella;
  también con su botón. El texto viaja en Unicode, sin depender de la distribución de teclado. Pide que el equipo
  controlado tenga también esta versión.

### Cambiado
- Android: tocar hace clic donde se toca, no donde estaba el puntero; con la pulsación larga se hace clic en el puntero.
- En la zona de iconos de Windows, el cliente se llama «RemoteSoc Connection».
- Icono nuevo, índigo como el resto de las aplicaciones y nítido en pequeño (`tools/generar-icono.py`).
- `install-service.ps1` admite `-Suffix` para convivir con otros servicios del mismo nombre, y no pisa los ajenos.

### Corregido
- Android: el doble toque mandaba tres clics.
- Tras reiniciarse el servidor, Android decía que no aceptaba las claves; ahora vuelve a entrar solo.
- El gestor se abría como remoto (2026.12.29.2 a .4) por cómo reconocía el nombre del ejecutable.
- Recibir un archivo con un nombre en uso cortaba la sesión.
- Al actualizar varias veces en un día, el servidor tardaba hasta un minuto en volver; ahora, 5 segundos siempre.
- Android: si una instalación había fallado, la siguiente enseñaba otra vez aquel error en vez de abrirse.
- El APK se firma con la clave común; el que estaba instalado llevaba la de depuración y hay que desinstalarlo una vez.

### Pendiente
- Android: Play Protect bloquea la actualización descargada del servidor propio («es posible que sea dañina»).

### Pruebas
- 237 pruebas.

## 2026.12.29.2 — RemoteSoc: nombre nuevo, más fluido, más seguro y Android rehecho

### Cambiado
- El programa se llama **RemoteSoc** en todas partes: ejecutables, servicios, carpetas y ficheros de
  configuración. Los clientes leen una vez la configuración antigua y la guardan con el nombre nuevo.
- **Aspecto común sOCratic** en Windows y Android: cabecera índigo, tarjetas, botones con icono, claro u
  oscuro según el sistema, en español e inglés.
- **Imagen fluida**: solo se envían las zonas que cambian, la calidad se adapta a la línea y el visor marca el
  ritmo. Medido por VPN y por internet: 30-32 imágenes por segundo y 17-40 ms de respuesta.
- La cabecera del visor enseña la respuesta en milisegundos, el tráfico y las imágenes por segundo.
- **Varias direcciones de servidor** (VPN e Internet) por orden de preferencia: se usa la primera que contesta y
  se vuelve a las anteriores en cuanto contestan.
- **Los servidores son servicios de Windows** de verdad; `install-service.ps1` genera las claves, limita quién las
  lee, abre el cortafuegos y sirve también para actualizar.
- Android rehecho sobre el protocolo actual: huella del certificado, configuración pegada de una vez, elegir pantalla
  y calidad, enviar archivos. La sesión sigue abierta con la app en segundo plano.

### Seguridad
- Clave de acceso para usar el servidor, huella de los certificados del servidor y del equipo, freno a quien prueba
  contraseñas y claves guardadas cifradas en cada equipo.
- Los paquetes salen **sin claves**; las propias se añaden aparte con `-PrivateConfig`.

### Corregido
- El equipo controlado se cerraba al comprimir la última zona de la pantalla (se leía más allá de la imagen).
- La cabecera del visor de Windows tapaba la parte alta del escritorio remoto.
- Un archivo se daba por enviado sin saber si había llegado entero; ahora lo confirma quien lo recibe, y la copia
  ya no frena la imagen.
- El portapapeles dejaba de llegar si la ventana se había escondido en la bandeja.
- Al denegar el control, el visor lo dice en vez de «la sesión se ha cortado».
- La actualización automática fallaba si la carpeta del programa tenía tildes o eñes.

### Pruebas
- 195 pruebas y **57,9 %** de cobertura sobre toda la app.

## 2026.12.07.1 — Menú de los cuadros de texto y la bandeja con un clic

- Cliente de Windows: **botón derecho en los cuadros de texto** (los de pedir un dato o una
  contraseña): Cortar, Copiar, Pegar y Seleccionar todo, con sus iconos y el aspecto común de los
  menús sOC (General §6.14), en vez del menú gris de Windows. En una contraseña oculta no se puede ni
  cortar ni copiar; lo que no se puede hacer sale apagado.
- **Un clic en el icono de la bandeja abre la ventana** (antes, doble clic), en el gestor y en el
  remoto; el botón derecho sigue sacando el menú.
- Pruebas: 174 (173 pasan, 1 omitida), también `WindowsAppTests`, que abre las ventanas.

## Sin versión nueva (2026-12-06) — Cobertura con la medida común

- Solo pruebas: `tools/cobertura.ps1` mide la cobertura de toda la app con el script común
  `Mobile/Shared/cobertura-app.py` (General §8.6: solo código ejecutable) y se borra el propio
  `tools/cobertura-app.py`. 173 pruebas (172 pasan, 1 omitida); **53,7 %** de toda la app.

## 2026.10.16.1 — Menús con el aspecto común de las apps sOC

Los menús del botón derecho, los de «▾» del visor y el del icono junto al reloj tienen el mismo
aspecto que en el resto de aplicaciones sOC, con iconos, en tema claro y oscuro.

### Cambiado
- Cliente de Windows: menús contextuales y de bandeja con el aspecto común de las apps sOC
  (General 6.14): tarjeta con esquinas redondeadas, iconos planos, resaltado índigo y tema claro u
  oscuro según Windows.

## 2026.10.03.1 — Pruebas del cliente de Windows

### Añadido
- El banco de pruebas maneja ahora también el **cliente de Windows de verdad** (WinForms) en un
  hilo STA: la ventana del gestor contra el servidor en proceso (conectar, lista por grupos, mover
  de grupo, RDP, conectar con contraseña, confirmar el control, bandeja, enviar ficheros), los
  diálogos propios, el cromo (barra, pantalla completa), el arranque con Windows, el aviso de
  errores, el portapapeles compartido y el actualizador. Lo que el cliente pide a Windows o a la
  red (HTTP, avisos, diálogos, programas, registro, portapapeles, elegir ficheros) pasa por
  `UiHooks`, que en las pruebas se cambia por dobles.
- **170 pruebas** (171 con la de extremo a extremo, que sigue detrás de `RSOC_E2E_RELAY=1`) y
  **50,8 %** de cobertura sobre toda la aplicación (antes 162 y 28,9 % con la misma medida, que ya
  no excluye el código generado por el compilador: los `async` y las lambdas cuentan).

### Pendiente
- Llegar al 90 %: faltan el cliente Android (≈ 540 líneas que no corren fuera de Android), las
  sesiones de vídeo con el núcleo nativo (`SessionHost`, `SessionViewer`, `ViewerForm`) y la
  ventana del agente (`RemoteForm`). El plan está en la lista de tareas.

## 2026.09.30.1 — Pruebas automatizadas y dos fallos corregidos

### Corregido
- **Servidor**: `/api/update/download` (sin autenticar) usaba el parámetro `platform` tal cual para
  formar la ruta del fichero; con `platform=..\carpeta` servía el `RSocClient.zip` de otra carpeta
  del disco, y `Android` con mayúsculas fallaba en discos que distinguen mayúsculas. Ahora solo
  existen `windows` y `android`, igual que en `/api/update/check`.
- **Clientes (Windows y Android)**: al recibir un fichero, un nombre `..`, vacío o con `:` hacía
  caer la sesión (se intentaba crear un fichero sobre la propia carpeta de descargas) o escribía un
  flujo alternativo de otro fichero en Windows. El nombre se limpia y, si no queda nada, se llama
  `archivo`. Una oferta repetida con el mismo id cierra el fichero anterior en vez de dejarlo abierto.

### Añadido
- 162 pruebas automatizadas (`dotnet test RemoteSoc.slnx`): protocolo, servidor en proceso,
  clientes y configuración. La de extremo a extremo con `RSocRelay.exe` va aparte
  (`RSOC_E2E_RELAY=1`) y ya no deja el relay vivo al terminar.

## 2026.09.27.1 — Un error inesperado ya no cierra los clientes

### Añadido
- Gestor global de excepciones (constitución general, 6.12). **Cliente Windows** (gestor y remoto):
  un error que no se esperaba en la interfaz se apunta en `logs\RSocClient.log` con su traza, sale
  un aviso en español o inglés y el cliente sigue abierto y conectado; ya no aparece el diálogo de
  WinForms con la traza y el botón «Salir». Las tareas no observadas también se registran.
- **Cliente Android**: lo mismo, enganchado en la clase `Application` antes de abrir ninguna
  pantalla; la traza va a logcat (etiqueta `RSoc`) y el aviso es un mensaje breve.
- **Servidor**: las excepciones de hilos y tareas sueltas quedan en `RSocServer.log`.

## 2026.06.18.3 — Primera version publicada como release

Los ejecutables adjuntos son el build del 2026-07-06 de esta version (servidor + relay, cliente
gestor y cliente remoto para Windows). Cambios posteriores del repositorio (rediseño indigo,
logging rotativo, actualizador) no llevan version nueva todavia: la siguiente release la pondra.

### Recuperado
- Este CHANGELOG habia desaparecido del repositorio en el primer commit de GitHub (2026-09-12);
  se recupera del historial (commit 3b522e1).


### Seguridad
- Sin credenciales por defecto en el repositorio: los ficheros de configuración versionados
  (`rsoc-server-config.json`, `rsoc-client-conf.json`) se publican con los campos sensibles vacíos;
  con credenciales vacías no se permite ningún login.

### Añadido
- Acceso y control remoto self-hosted desde cero (C++ / C# / ASP.NET Core), licencia MIT.
- Servidor: **RSocServer** (señalización + API REST + lista online + autoactualización + logging
  rotativo) y **RSocRelay** (reenvío emparejado por token).
- Cliente **Windows** (WinForms): agente + controlador + visor, captura DXGI, códec MJPEG (WIC),
  inyección de input, multimonitor, portapapeles y transferencia de ficheros.
- Cliente **Android** (.NET for Android): controlador y visor táctil.
- Cifrado: API por HTTPS y sesión por TLS extremo a extremo a través del relay.
- Autoactualización con verificación SHA-256 y rollout escalonado.
- Test de extremo a extremo (señalización + relay + flujo de bytes) y scripts PowerShell de build,
  empaquetado, instalación y despliegue (WinRM/OCI).

## Gobernanza

- Se incorpora la [constitución de proyectos de software](constitution/constitucion.md) como
  submódulo (`constitution/`) y se adopta como referencia de arquitectura, seguridad, versionado,
  publicación y mantenimiento.
