# Water Quality para World of Warships

[English](../README.md) · [繁體中文](README.zh-TW.md) · [简体中文](README.zh-CN.md) · [日本語](README.ja.md) · [Русский](README.ru.md) · [Français](README.fr.md) · [Deutsch](README.de.md) · [한국어](README.ko.md) · [Português (Brasil)](README.pt-BR.md) · **Español**

Compara los equipos, revisa el marcador de una batalla o consulta el rendimiento reciente de un jugador. La aplicación lee las repeticiones del juego sin programas adicionales.

⬇　**[Descargar para Windows](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　Windows 10 2004+　·　x64

<a name="guide"></a>

## De la alineación inicial a la repetición

**Primeros pasos** | **Batallas y repeticiones** | **Estadísticas**
:--- | :--- | :---
[Instalación e idioma](#install) | [Equipos](#teams) | [Karma](#karma) · [★ Batallas de clanes](#clan-battles)
[Ajustes → General](#settings) | [Comparar equipos](#compare) | [Estadísticas](#stats)
[Apariencia](#appearance) | [Historial](#history) | [Global](#overall)
[Ocultar barra lateral](#wide) | [Chat de batalla](#chat) | [Seguimiento](#tracker)
[Actualizaciones](#updates) | [Informe](#report) | [Historial compartido y datos locales](#data)

> Sigue una batalla desde la lista de equipos hasta los resultados. Las capturas muestran cuentas y estadísticas ficticias.

<a name="teams"></a>

## 01　Evalúa a tus rivales al empezar la batalla

Durante la carga, abre «Equipos». A la izquierda están los aliados y a la derecha los enemigos. Compara barcos de la misma clase y nivel. El color de la fila indica el PR global. Comprueba después la experiencia del rival con ese barco. Pulsa la imagen para ampliarla.

[![Equipos](screenshots/es-es/teams.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/teams.png)

> Captain_P tiene un 59,5 % de victorias en la cuenta y un 52,2 % en 207 batallas con el Yamato. Fíjate en el número de batallas. Un guion indica que falta el dato.

<a name="karma"></a>

### Equipos · Karma

El número junto al nombre es el karma, que refleja elogios y denuncias. Un guion indica que faltan datos. En el historial, el karma actual aparece en turquesa.

<a name="clan-battles"></a>

### ★ Batallas de clanes

Una estrella dorada ★ junto al nombre indica al menos una Batalla de clanes en la última temporada que muestra el servidor o en la anterior. La estrella tampoco aparece si las estadísticas son privadas o no están disponibles.

La opción está activada de forma predeterminada. Para ocultar las estrellas y detener las consultas, desactiva esta opción.

**Ajustes → Apariencia → Mesa de equipo → Marcar con ★ a quienes jugaron Batallas de clanes**

La estrella dorada cambia de tamaño con la letra del nombre. Compara el espacio a la izquierda de NorthBay en la primera fila de los aliados en ambas imágenes del mismo equipo.

**Estrellas activadas**

[![Estrellas activadas](screenshots/es-es/clan-stars-on.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/clan-stars-on.png)

**Estrellas desactivadas**

[![Estrellas desactivadas](screenshots/es-es/clan-stars-off.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/clan-stars-off.png)

[↑ Índice](#guide)

<a name="wide"></a>

### Ocultar barra lateral

Oculta la barra lateral para ampliar las tablas de ambos equipos. Pulsa ☰ arriba a la izquierda para volver a mostrarla.

[![Ocultar barra lateral](screenshots/es-es/wide.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/wide.png)

<a name="compare"></a>

### Comparar equipos

Abre **Comparar equipos**. El gráfico superior ordena a los jugadores por porcentaje de victorias y el inferior muestra la distribución. A la derecha, comprueba cuántos perfiles son públicos antes de comparar la media, la mediana y los tipos de barco.

[![Comparar equipos](screenshots/es-es/compare.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/compare.png)

[↑ Índice](#guide)

<a name="install"></a>

## 02　Instalación e idioma

**Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

1. Este archivo ya incluye .NET. Haz clic derecho y selecciona Extraer todo.
2. Ejecuta `水質檢測器.exe`. En Ajustes → General, elige la carpeta que contiene `WorldOfWarships.exe` y comprueba el servidor.
3. Para mantener la interfaz en español y los nombres de los barcos en inglés, elige English en la segunda lista. Activa los nombres abreviados para que Vittorio Veneto aparezca como V. Veneto. Revisa la vista previa y pulsa Guardar.

[![Instalación e idioma](screenshots/es-es/settings.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/settings.png)

[↑ Índice](#guide)

<a name="settings"></a>

## 03　Ajustes → General

**Iniciar Water Quality al abrir World of Warships**

Detecta el juego en segundo plano después de iniciar sesión en Windows, incluso cuando esta ventana está cerrada.

[![Iniciar Water Quality al abrir World of Warships](screenshots/es-es/start.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/start.png)

<a name="appearance"></a>

**Apariencia**　Ajusta por separado el tamaño de los nombres y las estadísticas.

[![Apariencia](screenshots/es-es/appearance.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/appearance.png)

**Fondo**　Elige una imagen y ajusta la transparencia.

**Actualizaciones y ayuda**　Descargar e instalar actualizaciones automáticamente

[↑ Índice](#guide)

<a name="history"></a>

## 04　Buscar una batalla

En Historial, elige tu cuenta y busca por fecha, mapa o barco. Despliega el día y selecciona North. Pulsa Mostrar en la pantalla principal para comparar los equipos o Resultado de la batalla para ver el marcador. Puedes exportar a CSV esa batalla o toda la lista filtrada.

[![Buscar una batalla](screenshots/es-es/history.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/history.png)

Escribe `North` para ver las dos batallas en ese mapa de las 12 registradas. Pulsa × para borrar el filtro.

[![Historial · North](screenshots/es-es/filter.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/filter.png)

Si solo se conserva la lista de jugadores, la aplicación consulta sus estadísticas en segundo plano. Verás el progreso al pie de la ventana. La próxima vez que abras la aplicación, la consulta continuará donde se quedó.

> Si falta una batalla, borra los filtros y revisa la cuenta, la carpeta del juego y las repeticiones.

[↑ Índice](#guide)

<a name="chat"></a>

## 05　Consulta el chat de la batalla

Abre «Chat de batalla» y elige la repetición. En 00:22 Captain_B escribe al equipo y en 00:26 Captain_A responde solo a la división. El tiempo se cuenta desde el inicio de la repetición. Solo se muestran los mensajes recibidos por quien la grabó.

[![Chat de batalla](screenshots/es-es/chat.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/chat.png)

[↑ Índice](#guide)

<a name="report"></a>

## 06　Interpretar los resultados

Con el Yamato, Captain_A infligió 123 456 puntos de daño, hundió dos barcos, derribó cuatro aviones y obtuvo 1840 de EXP base (BXP). El PR de 2090 compara esa batalla con los valores de referencia del barco. El MC estima la contribución a partir del resultado disponible.

[![Resultado de la batalla · Columnas detalladas](screenshots/es-es/score.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/score.png)

> Un guion indica que falta información. El cero es un valor registrado. Para ver la repetición en el juego, comprueba que aún tienes el archivo .wowsreplay original y que tu versión del juego es compatible.

[↑ Índice](#guide)

<a name="stats"></a>

## 07　Consultar a un jugador

Estadísticas se abre en Recientes. Selecciona tu cuenta o escribe el nombre exacto del jugador, elige el servidor y pulsa Buscar. Comprueba el nombre del informe. Cambia el periodo o abre Global para ver las estadísticas acumuladas.

[![Consultar a un jugador](screenshots/es-es/recent.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/recent.png)

> En el ejemplo, el jugador ganó dos de tres batallas en siete días, con un daño medio de 103 456. Si junto al PR aparece 35/43, se han usado 35 de 43 batallas. Los perfiles privados, la falta de registros anteriores y las repeticiones incompletas pueden dejar huecos.

### Cómo leer las estadísticas

BXP es la experiencia base. Un guion indica que el dato no se ha podido verificar. Una consulta posterior muestra las estadísticas públicas en el momento de la consulta.

<a name="overall"></a>

### Global

Compara el número de batallas y el porcentaje de victorias en solitario y en división. El gráfico de anillo muestra la distribución por tipo de barco y las barras indican las batallas por nivel.

[![Global](screenshots/es-es/overall.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/overall.png)

[↑ Índice](#guide)

<a name="tracker"></a>

## 08　Seguir a otros jugadores

Seguimiento cuenta una vez por batalla a cada aliado y rival, salvo a ti. Elige el periodo, busca el nombre, selecciona la fila y pulsa Seguir. Puedes filtrar la lista para ver solo los jugadores con estrella. En el ejemplo coincidiste siete veces con Captain_B.

[![Seguir a otros jugadores](screenshots/es-es/tracker.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/tracker.png)

[↑ Índice](#guide)

<a name="data"></a>

## 09　Historial compartido y datos locales

El registro automático está activado de forma predeterminada. Si actualizas desde la versión 2.4.27 o una anterior, se activa una vez aunque lo hubieras desactivado. Puedes desactivarlo en **Ajustes → General** y seguir haciendo consultas manuales.

Para consultar a diario las estadísticas públicas en Vortex, el servicio solo recibe el servidor y el ID de cuenta de cada jugador de ambos equipos. No se envían nombres, asignaciones de equipo, identificadores de batalla, mensajes ni repeticiones. El historial se conserva unos 31 días desde la última consulta o alta y se elimina al confirmar que el perfil es privado. La primera consulta depende del historial disponible. La caché, el historial y los registros abreviados se guardan en los datos locales de aplicaciones de Windows. La base de datos de PotatoAlert se abre en modo de solo lectura.

[↑ Índice](#guide)

<a name="updates"></a>

## Actualizaciones

**Ajustes → Actualizaciones y ayuda → Buscar actualizaciones**

[![Actualizaciones](screenshots/es-es/updates.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/es-es/updates.png)

La aplicación busca actualizaciones al iniciarse y cada hora. Solo avisa una vez por versión en cada sesión. Si activas la instalación automática en **Actualizaciones y ayuda**, la cuenta atrás de 60 segundos se pausa al volver al juego. Se pueden reanudar las descargas. Antes de instalar y reiniciar, la aplicación comprueba el tamaño y el SHA-256.

[↑ Índice](#guide) · [Compilación y pruebas](#build)

<a name="build"></a>

## Compilación y pruebas

Windows x64 · .NET 10 SDK · PowerShell 7 · Rust stable (`x86_64-pc-windows-msvc`) · MSVC C++ Build Tools

Rust procesa las repeticiones en streaming. C# se ocupa de la puntuación, el historial, la interfaz y el análisis alternativo. La biblioteca nativa está incluida. Para usar la API pública de WG, configura `WATER_QUALITY_WG_APP_ID`. De lo contrario, se usa Vortex.

```powershell
cargo build --manifest-path .\ReplayCore\Cargo.toml --release --locked
dotnet run --project .\Regression\WaterQuality.Regression.csproj -c Release
.\Publish.ps1 -OutputDirectory .\publish
```

Sustituye la ruta del juego y el número de informes previstos (649 en el ejemplo). Los comandos miden el rendimiento tras el calentamiento, comparan los resultados de C# y Rust sin caché y verifican los informes guardados en modo de solo lectura.

```powershell
dotnet run --project Regression -c Release -- --bench-replays C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --replay-parity C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --verify-saved C:\Games\World_of_Warships 649
```

[↑ Índice](#guide)
