# RemoteSoc (RemoteSoc)

Acceso y control remoto self-hosted: servidor de señalización y API (`src/RemoteSocServer`), relay nativo
(`src/RemoteSocRelay`), cliente de Windows (`client-windows`) y cliente de Android (`client-android`).
Cambios en [CHANGELOG.md](CHANGELOG.md); paquetes en las releases del repositorio.

## Pruebas

A 2026-12-07: **174 pruebas** (173 pasan, también `WindowsAppTests`, que abre las ventanas, 0 fallan; 1 omitida: la de extremo a extremo con
`RemoteSocRelay.exe`, que solo corre con `REMOTESOC_E2E_RELAY=1`). El banco tarda **unos 19 s** (`dotnet test
--no-build`, con cobertura y el equipo cargado).

- Cobertura sobre toda la app: **53,7 %** (1708 de 3181 líneas ejecutables de C#; antes 50,8 % con
  el script propio). Falta sobre todo el cliente Android (no corre fuera de Android), las sesiones de
  vídeo con el núcleo nativo (captura DXGI y códec) y la ventana del agente; el plan para llegar al
  90 % está en la lista de tareas.
- Las ventanas WinForms se prueban de verdad en un hilo STA: la del gestor contra el servidor en
  proceso, los diálogos, el cromo, el arranque con Windows, el aviso de errores, el portapapeles y
  el actualizador. Lo que va a Windows o a la red pasa por `UiHooks` (dobles en las pruebas): ni
  red de verdad, ni avisos que bloqueen, ni registro ni portapapeles de quien trabaja.

**Cómo se cuenta «toda la app»** (`tools/cobertura.ps1`, General §8.6): con la **medida común**
de todas las apps, `Mobile/Shared/cobertura-app.py` (desde el 2026-12-06). Solo código ejecutable:
todos los `.cs` del repositorio salvo `obj/`, `bin/`, generados y el proyecto de pruebas; lo que el
banco compila cuenta lo que marca coverlet, sin excluir `CompilerGeneratedAttribute`; lo que no
compila (el cliente Android) se estima con las mismas reglas y entra sin cubrir.

```
dotnet build RemoteSoc.slnx -m:1 -nodeReuse:false -p:UseSharedCompilation=false
dotnet test RemoteSoc.slnx --no-build

# Cobertura
pwsh tools/cobertura.ps1             # pruebas + cobertura de toda la app + tiempo
pwsh tools/cobertura.ps1 --detalle   # y la cifra de cada fichero
```
