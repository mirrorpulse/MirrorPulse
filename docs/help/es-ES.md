# Primeros pasos con MirrorPulse

Descarga el MSI de tu arquitectura desde [GitHub Releases](https://github.com/mirrorpulse/MirrorPulse/releases). Instalación solo para tu cuenta. Al iniciar elige una carpeta NTFS local vacía separada de los orígenes.

Instala la edición adecuada para tu PC con Windows 11 y ábrela desde Inicio.
Consulta las [versiones y arquitecturas de Windows admitidas](../windows-support.md).

1. Abre el inicio rápido y comprueba dónde aparecerán los archivos en el
   Explorador de archivos. Si omites la configuración, puedes retomarla desde
   «Acerca de».
2. Para la primera prueba sin conexión, elige el adaptador de carpetas locales.
   Usa una carpeta de prueba fuera de la carpeta de sincronización de MirrorPulse.
   Escribe el nombre que se mostrará en el Explorador, revisa la configuración
   y guárdala. Para WebDAV o SMB, usa los datos del servidor y las credenciales
   de tu proveedor de almacenamiento.
3. Espera al primer análisis. Cuando puedas abrir la carpeta en el Explorador,
   entra en la conexión y lee un archivo de prueba. Guarda un cambio pequeño y
   compruébalo en la carpeta de origen. Si la conexión requiere atención,
   abre su configuración desde Inicio o desde la página de adaptadores.

Pulsa el icono de MirrorPulse en el área de notificación para volver a abrir la
ventana. La sincronización sigue activa al cerrarla. Para detener esta edición,
elige salir y detener la sincronización en los ajustes. Puedes elegir si la
aplicación se inicia al entrar en Windows.

Consulta los archivos afectados y las opciones disponibles en el centro de
conflictos. Compara las versiones local y remota antes de decidir. Antes de
desconectar una carpeta de sincronización, usa la vista previa de eliminación
de marcadores en los ajustes. Conserva los cambios pendientes y revisa la
vista previa antes de confirmar.

Selecciona el idioma de la interfaz en los ajustes y vuelve a abrir la
aplicación. En PowerShell, prueba `mp --language es-ES --help` o `mp status`.
La [referencia de la línea de comandos](../cli.md) incluye la sintaxis y la recuperación.

## Instalar un adaptador firmado

En **Configuración → Instalar adaptador**, selecciona el paquete. Se rechazan los paquetes sin firma. Para un editor nuevo, selecciona su clave pública y comprueba por un canal independiente el identificador, el editor, la finalidad del adaptador y la huella de la clave. El proceso puede acceder a archivos y a la red con tu cuenta de Windows. Tras verificar los datos, concede tu confianza y confirma la instalación por separado.

Puedes revocar la confianza en la lista de editores. Esto impide nuevos inicios en esta edición. Desactiva por separado las implementaciones en ejecución. Tras instalar una actualización, cada implementación conserva su versión hasta que la cambies en **Adaptadores**.

## Si la aplicación no se inicia

Conserva la aplicación instalada y deja los archivos en su sitio. Cierra el
programa que esté bloqueando `config.json`. Comprueba que la aplicación puede
leer y escribir en su carpeta de datos. Si el disco está lleno, libera espacio
fuera de esa carpeta. Pulsa **Actualizar** en la misma ventana. Si el problema
persiste, facilita al equipo de soporte solo el código de error y la versión de
la aplicación. Mantén en privado la configuración y las copias de seguridad.

## Comprobar la sincronización sin cambiar archivos

Abre la aplicación y PowerShell con la misma cuenta de Windows. Sustituye `mp` por el alias de la edición personalizada. Busca la etiqueta de la lista de raíces en la carpeta de sincronización. Incluso una implementación única tiene su propia subcarpeta. Mantén los resultados en privado.

```powershell
mp --json --no-start host status
$LASTEXITCODE
mp --json --no-start root list
$LASTEXITCODE
mp --json --no-start conflict list
$LASTEXITCODE
```

Consulta el código de salida tras cada comando. 0 indica que la consulta tuvo éxito. Con 3 comprueba que el Host esté activo. Con 5 renueva las credenciales en el formulario. Con 6 revisa los permisos del origen. Con 11 consulta la operación original antes de repetirla. Sin conexión, conserva los cambios y espera para abrir los archivos que solo están en línea.

Compara la ruta, la implementación y las versiones. `Retry` repite la operación original. `DeleteLocal` conserva una copia de recuperación y no modifica el servidor. `DeleteRemote` afecta a otros dispositivos. Si falta una opción, consulta el motivo y conserva ambas copias. No confirmes una revisión distinta.

## Actualizar, migrar o desinstalar

Guarda una copia independiente y actualiza la misma edición sin desinstalarla. Revisa cada implementación al cambiar la versión del Adapter. Si falla la migración, detente y conserva la base de datos y sus diarios juntos. Protege las credenciales y los diagnósticos. Solo los servicios configurados reciben archivos sincronizados. MirrorPulse no envía telemetría.

Reconecta los orígenes, termina las operaciones y cierra los editores. En Configuración, elige «Desconectar la raíz de sincronización». Verifica que puedas abrir los archivos localmente antes de quitar la edición en Configuración de Windows. Para desconectar temporalmente, consulta la vista previa. Liberar archivos verificados disponibles solo en línea quita los marcadores locales y conserva el contenido remoto. No modifiques los archivos hasta volver a montar la carpeta. Si falla la verificación, conserva ambas copias y contacta con soporte.

[CLI](../cli.md) · [MirrorPulse Issues](https://github.com/mirrorpulse/MirrorPulse/issues)

## Actualizaciones y privacidad

Mientras se ejecuta, la aplicación consulta las versiones públicas en GitHub como máximo una vez cada 24 horas, incluidos los intentos fallidos. GitHub recibe tu dirección IP y una solicitud que identifica el repositorio y la aplicación. No se envían nombres de archivos, credenciales ni datos sincronizados. Desactiva la opción en Acerca de o con `mp update disable`. Usa `mp update check` para consultar manualmente. La versión preliminar acepta versiones preliminares y estables. El canal estable solo acepta versiones estables. Descarga el MSI para tu procesador en la página de la versión. Mantén activada la protección de Windows. Si el archivo no está firmado, verifica el origen y el SHA-256 publicado antes de decidir si lo ejecutas.

## Reparación, recuperación y eliminación permanente

Sal y detén la sincronización. Abre el mismo MSI con la misma cuenta y elige Reparar o adapta la ruta en `msiexec /fa "C:\Path\MirrorPulse.msi"`. Si la actualización falla, comprueba `mp --version` y tus archivos antes de reintentar. No uses una versión anterior con un catálogo más reciente.

Si Windows muestra dos versiones de la misma edición tras fallar la actualización, no abras la anterior. Haz una copia de seguridad. Prepara la desinstalación con la versión nueva y comprueba la desconexión. Quita solo la versión anterior y repara la nueva con su MSI. Si no puedes distinguirlas o falla la desconexión, detente y contacta con soporte.

Para migrar una prueba MSIX, termina las transferencias, guarda copias de todos los archivos, incluidos los que solo están en línea, desconecta y verifica las copias antes de desinstalar. Con el MSI, elige una carpeta vacía y vuelve a autorizar cada implementación. No copies bases activas. No hay conversión automática.

Si una implementación retirada deja una carpeta no vacía, conserva la carpeta y la unidad originales. Reconecta el origen y compara una copia independiente. No vacíes la carpeta ni fuerces la retirada de la raíz. Si hay marcadores o cambios pendientes, conserva la aplicación y contacta con soporte.

La desinstalación conserva la configuración y las credenciales protegidas. Solo para una limpieza permanente tras verificar la desconexión y desinstalar, guarda una copia privada y selecciona explícitamente la carpeta y clave de registro de esta edición. Verifica su identidad antes de eliminarlas. Conserva la carpeta sincronizada y el origen. Si tienes dudas, conserva la configuración.

| Edición | Datos | Registro |
|---|---|---|
| `standard` | `%LOCALAPPDATA%\MirrorPulse` | `HKCU\Software\MirrorPulse\Editions\standard` |
| `sample-drive` | `%LOCALAPPDATA%\MirrorPulse.sample-drive` | `HKCU\Software\MirrorPulse\Editions\sample-drive` |
