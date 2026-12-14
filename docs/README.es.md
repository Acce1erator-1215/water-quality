# Water Quality para World of Warships

[繁體中文](../README.md) · [English](README.en.md) · [简体中文](README.zh-CN.md) · [日本語](README.ja.md) · [Русский](README.ru.md) · [Français](README.fr.md) · [Deutsch](README.de.md) · [한국어](README.ko.md) · [Português (Brasil)](README.pt-BR.md) · **Español**

Compara los equipos, revisa el marcador de una batalla o consulta el rendimiento reciente de un jugador. La aplicación lee las repeticiones del juego sin programas adicionales.

⬇　**[Descargar para Windows](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　**[Guía ilustrada](manual/es-es.md)**

![Equipos](manual/images/es-es-teams.png)

[Instalación e idioma](manual/es-es.md#install)　 · 　[Evalúa a tus rivales al empezar la batalla](manual/es-es.md#teams)　 · 　[Buscar una batalla](manual/es-es.md#history)　 · 　[Interpretar los resultados](manual/es-es.md#report)　 · 　[Consultar a un jugador](manual/es-es.md#stats)

---

## Primeros pasos

> **Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)
>
> Este archivo ya incluye .NET. Haz clic derecho y selecciona Extraer todo.

1. Extrae todo el contenido del ZIP y ejecuta `水質檢測器.exe`.
2. En **Ajustes → General**, elige la carpeta donde está `WorldOfWarships.exe`, el servidor y el idioma de la interfaz. Puedes elegir por separado el idioma de los nombres de los barcos.
3. En **Historial**, selecciona una batalla para ver ambos equipos o exportar los datos en CSV. Si solo se conserva la lista de jugadores, la aplicación consulta sus estadísticas en segundo plano. Verás el progreso al pie de la ventana. La próxima vez que abras la aplicación, la consulta continuará donde se quedó.

**Karma**　El número junto al nombre es el karma, que refleja elogios y denuncias. Un guion indica que faltan datos. En el historial, el karma actual aparece en turquesa.

**Ajustes → General**　Iniciar Water Quality al abrir World of Warships

Detecta el juego en segundo plano después de iniciar sesión en Windows, incluso cuando esta ventana está cerrada.

---

## Cómo leer las estadísticas

En **Estadísticas**, cambia entre **Recientes** y **Global**. BXP es la experiencia base. Si aparece 35/43 junto al PR, se han tenido en cuenta 35 de las 43 batallas. Un guion indica que el dato no se ha podido verificar. Una consulta posterior muestra las estadísticas públicas en el momento de la consulta.

## Historial compartido y datos locales

El registro automático está activado de forma predeterminada. Si actualizas desde la versión 2.4.27 o una anterior, se activa una vez aunque lo hubieras desactivado. Puedes desactivarlo en **Ajustes → General** y seguir haciendo consultas manuales.

Para consultar a diario las estadísticas públicas en Vortex, el servicio solo recibe el servidor y el ID de cuenta de cada jugador de ambos equipos. No se envían nombres, asignaciones de equipo, identificadores de batalla, mensajes ni repeticiones. El historial se conserva unos 31 días desde la última consulta o alta y se elimina al confirmar que el perfil es privado. La primera consulta depende del historial disponible. La caché, el historial y los registros abreviados se guardan en los datos locales de aplicaciones de Windows. La base de datos de PotatoAlert se abre en modo de solo lectura.

## Actualizaciones

La aplicación busca actualizaciones al iniciarse y cada hora. Solo avisa una vez por versión en cada sesión. Si activas la instalación automática en **Actualizaciones y ayuda**, la cuenta atrás de 60 segundos se pausa al volver al juego. Se pueden reanudar las descargas. Antes de instalar y reiniciar, la aplicación comprueba el tamaño y el SHA-256.

<details>
<summary><strong>Compilación y pruebas</strong></summary>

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

</details>
