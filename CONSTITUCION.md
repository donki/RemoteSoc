# Constitución — RemoteSoc

> Reglas que solo obligan a **RemoteSoc**. Amplía la constitución común del submódulo
> [`constitution/`](constitution/README.md); solo la contradice donde lo dice expresamente, como
> excepción ([General §10](constitution/CONSTITUCION-GENERAL.md)).
>
> Hasta el 2027-01-01 estas reglas estaban en la constitución común (Anexo F).
>
> **Última actualización: 2027-01-01**

---

RemoteSoc (acceso remoto) forma parte de la familia sOCratic y comparte el **mismo sistema de
diseño índigo** ([Anexo E.5](constitution/constitucion.md)) en todos sus clientes.

## 1. Cliente Android (`client-android/RemoteSoc.Android`)
- App Android nativa en C# (sin MAUI/XAML): la paleta vive en `AndroidTheme.cs`. Barra de app /
  estado, superficies, texto y acentos usan la paleta índigo por rol (Primary `#3525CD`,
  PrimaryDark `#2A1CB8`, fondos/superficies/texto de E.5). Los indicadores de estado de conexión
  (verde/ámbar/rojo) se mantienen por ser **semánticos**.

## 2. Cliente Windows (`client-windows/RemoteSoc.WindowsApp`, WinForms)
- **Ventana estándar del sistema**: barra de título nativa del SO con sus botones
  (minimizar/maximizar/cerrar) y borde redimensionable estándar. **Nada** de chrome de ventana
  personalizado ni barra de título dibujada a mano.
- **Componentes estándar** de WinForms con su aspecto por defecto donde antes había pintado a medida.
- Esquema **índigo** en los componentes (acentos, cabeceras, botones primarios `#3525CD` texto
  blanco); la barra de título nativa no se recolorea. El lienzo de vídeo remoto conserva su fondo
  oscuro (es el viewport, no cromo).
- Bajo la barra nativa va la **cabecera índigo** de la familia (`ChromeForm`), con el estado y los botones de icono.
  Claro u oscuro según Windows; todos los colores salen de `Theme`.
- Los paquetes que se publican van **sin claves ni direcciones**; las de una instalación se añaden aparte.
