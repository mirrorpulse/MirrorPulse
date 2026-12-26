# Primeros pasos con MirrorPulse

Instala la edición adecuada para tu PC con Windows 11 y ábrela desde Inicio.
Consulta las [versiones y arquitecturas de Windows admitidas](../windows-support.md).

1. Abre el inicio rápido y comprueba dónde aparecerán los archivos en el
   Explorador de archivos. Si omites la configuración, puedes retomarla desde
   los ajustes.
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
