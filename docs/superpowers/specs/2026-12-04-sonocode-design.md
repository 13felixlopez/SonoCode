# SonoCode — Especificación de Diseño

**Fecha:** 2026-12-04  
**Plataforma:** Android (.NET MAUI)  
**Modo de operación:** 100% Offline (sin servidores ni bases de datos externas)  
**Repositorio:** `D:\Disco D\Proyectos\AppSonido`

---

## 1. Visión General

**SonoCode** es una aplicación Android creada en **.NET MAUI** que permite transformar cualquier archivo de audio de hasta **90 segundos** en una **Tarjeta Sonora descargable en formato PNG**, funcionando conceptualmente como un código QR para sonido, 100% offline.

Para resolver el límite físico entre la cantidad de datos que caben en un archivo PNG y lo que una cámara puede leer de forma fiable, SonoCode utiliza una **arquitectura de Doble Capa**:

1. **Capa HD (Subida de imagen PNG):** El audio comprimido original (hasta 90s) se incrusta sin pérdida dentro de un chunk privado estándar del archivo PNG (`sNDa`). Al subir la imagen PNG en la app, se extrae y reproduce el **audio original exacto**.
2. **Capa Visual (Escaneo con cámara / Fallback de screenshot):** La tarjeta muestra una forma de onda estética y una **banda espectral codificada** delimitada por 4 marcadores de esquina (fiducials). Al escanear con cámara (o al subir una captura/foto que perdió metadatos PNG), la app lee esa banda espectral y **sintetiza el sonido 100% offline** en el dispositivo.

---

## 2. Identidad Visual (Marca y Logo)

- **Nombre:** `SonoCode`
- **Estilo visual:** Moderno, minimalista, alto contraste, enfoque táctil limpio (dark-first con opción de tema claro en las tarjetas exportadas).
- **Logo:** Ícono de esquinas redondeadas sobre fondo oscuro profundo (`#0F172A`), compuesto por un marco de escaneo de 4 esquinas (evocando un escáner QR) que encierra 5 barras de onda sonora verticales con gradiente cian a violeta (`#22D3EE` → `#8B5CF6`).
- **Uso del logo:**
  - Ícono oficial de la app Android (`AppIcon`) y pantalla de inicio (`SplashScreen`).
  - Cabecera / marca de agua discreta dentro de cada Tarjeta Sonora PNG generada.

---

## 3. Experiencia de Usuario y Pantallas (UX)

Navegación mediante `Shell` con **2 pestañas inferiores** (`Crear` y `Escanear`):

### 3.1 Pestaña "Crear" (Audio → Tarjeta PNG)
1. **Selección de audio:** Botón principal para elegir un archivo del almacenamiento Android (`.mp3`, `.m4a`, `.wav`, `.ogg`, `.aac`).
   - Validación inmediata: si la duración supera **90.0 segundos**, muestra un aviso claro con la duración detectada y rechaza la carga sin bloquear la app.
2. **Configuración ligera:**
   - Campo opcional de **Título** (por defecto el nombre del archivo sin extensión, máximo 40 caracteres).
   - Selector de **Tema de tarjeta** (3 estilos):
     - *Medianoche* (fondo `#0F172A`, gradiente `#22D3EE` → `#8B5CF6`, texto claro).
     - *Papel Claro* (fondo `#F8FAFC`, gradiente `#0284C7` → `#4F46E5`, texto oscuro).
     - *Cian Neón* (fondo `#090D16`, gradiente `#10B981` → `#06B6D4`, texto claro).
3. **Vista previa y pre-escucha:**
   - Renderizado de la Tarjeta Sonora (`1080 × 1500 px`) mostrada en vivo.
   - Mini barra de reproducción (Play/Pausa + progreso) para verificar el audio seleccionado.
4. **Exportación:**
   - **Guardar PNG:** guarda el archivo en `Pictures/SonoCode` vía `MediaStore` de Android y muestra confirmación.
   - **Compartir PNG:** abre el selector nativo de Android (`Share.Default`) con una nota discreta recomendando compartirlo como archivo/documento para conservar el audio original HD.

### 3.2 Pestaña "Escanear" (Imagen o Cámara → Audio)
1. **Dos acciones principales:**
   - **Subir Imagen:** abre el selector de galería/archivos de Android.
     - Intenta primero decodificar el chunk `sNDa` → si existe y pasa la verificación de integridad, carga el **Audio Original** con insignia *"Audio Original (HD)"*.
     - Si no existe el chunk (por ejemplo, captura de pantalla o foto reenviada), aplica fallback automático a la decodificación de la banda espectral y muestra la insignia *"Modo Visual (Síntesis)"*.
   - **Escanear con Cámara:** abre una pantalla modal de cámara con un **marco guía alineado** que indica dónde encuadrar los 4 marcadores de la tarjeta. Al capturar la foto, recorta/rectifica la zona de la banda espectral, decodifica las frecuencias y sintetiza el audio offline.
2. **Reproductor de resultado:**
   - Muestra la miniatura de la tarjeta cargada, el modo detectado (*Audio Original* o *Modo Visual*), duración total, barra de progreso interactiva y botón grande de Play/Pausa.

---

## 4. Arquitectura de la Solución

La solución `SonoCode.sln` se divide en 3 proyectos para aislar el motor matemático/gráfico de las APIs de Android y facilitar pruebas unitarias reproducibles en Windows:

```text
AppSonido/
├── SonoCode.sln
├── src/
│   ├── SonoCode.Core/          # Biblioteca .NET pura (sin dependencias Android)
│   │   ├── Models/             # AudioPayload, SpectralFrame, CardTheme, DecodeResult
│   │   ├── Audio/              # WaveformAnalyzer (RMS + FFT), SoundSynthesizer (WAV)
│   │   ├── Imaging/            # PngAudioCodec (chunk sNDa), SpectralBandCodec, CardRenderer (SkiaSharp)
│   │   └── Interfaces/         # IAudioProcessor, IAudioPlayer, IGallerySaver
│   └── SonoCode/               # App .NET MAUI (solo TargetFramework Android)
│       ├── ViewModels/         # CreateViewModel, ScanViewModel (CommunityToolkit.Mvvm)
│       ├── Views/              # CreatePage, ScanPage, CameraScanPage
│       ├── Resources/          # AppIcon, Splash, Images, Styles
│       └── Platforms/Android/  # AndroidAudioProcessor, AndroidAudioPlayer, AndroidGallerySaver
└── tests/
    └── SonoCode.Tests/         # Pruebas unitarias xUnit (ejecutables en Windows)
```

---

## 5. Especificación Técnica del Motor (`SonoCode.Core`)

### 5.1 Formato del Chunk PNG `sNDa` (Capa HD)
El PNG generado por `SkiaSharp` es un PNG estándar. Antes del chunk final `IEND`, `PngAudioCodec` inserta un chunk privado ancilar (no crítico, seguro para copiar/ignorar por visores estándar) llamado **`sNDa`** (lowercase inicial = ancilar, uppercase segunda letra = privado).

Estructura binaria del payload dentro de `sNDa`:

| Offset | Tamaño | Campo | Descripción |
| --- | --- | --- | --- |
| `0` | 4 bytes | `Magic` | ASCII `SCOD` (`0x53 0x43 0x4F 0x44`) |
| `4` | 1 byte | `Version` | `0x01` |
| `5` | 1 byte | `Format` | `1=M4A/AAC`, `2=MP3`, `3=WAV`, `4=OGG` |
| `6` | 4 bytes | `DurationMs` | `uint32` little-endian (`1..90000`) |
| `10` | 4 bytes | `AudioLength` | `uint32` little-endian (tamaño en bytes del audio) |
| `14` | 8 bytes | `HashPrefix` | Primeros 8 bytes del SHA-256 del audio payload |
| `22` | `N` bytes | `AudioBytes` | Stream comprimido del audio original |

- **Integridad:** Además del CRC32 obligatorio del estándar PNG para el chunk, se verifica `HashPrefix` al decodificar.
- **Límite de tamaño:** `AndroidAudioProcessor` comprime audios pesados (ej. WAV o MP3 de alto bitrate > 600 KB) a AAC/M4A mono ~32 kbps (~360 KB máximo para 90s). Audios ya compactos (≤ 600 KB) se incrustan tal cual para preservar fidelidad original sin recomprimir.

### 5.2 Diseño de la Tarjeta Sonora (`1080 × 1500 px`)
- **Cabecera (`y: 60..240`):** Logo SonoCode, título del audio y etiqueta de duración (`MM:SS`).
- **Forma de Onda Estética (`y: 280..860`):** 96 barras redondeadas centradas verticalmente, altura proporcional al RMS normalizado de cada segmento, rellenas con gradiente lineal del tema.
- **Banda Espectral Escaneable (`y: 940..1380`, `x: 90..990`):**
  - **4 marcadores fiduciales** (cuadrados concéntricos negro-blanco-negro de `54 × 54 px` en las 4 esquinas de la región espectral) para localización y corrección de perspectiva.
  - **Fila de calibración y metadatos (fila superior interna):**
    - 4 bloques de referencia de luminancia (niveles 0, 1, 2, 3) para calibrar automáticamente el contraste bajo distintas condiciones de luz de cámara.
    - 8 bits codificados en alto contraste que almacenan la duración en segundos (`1..90`) + 4 bits de paridad/checksum.
  - **Grilla Espectral (`64 columnas × 16 filas`):**
    - 64 segmentos uniformes a lo largo de la duración del audio.
    - 16 bandas de frecuencia en escala logarítmica musical de **110 Hz (A2)** a **3520 Hz (A7)**.
    - Cada celda se pinta con uno de **4 niveles discretos de luminancia** (0 = silencio, 1 = suave, 2 = medio, 3 = fuerte), robustos frente a desenfoque leve o iluminación irregular de cámara.
- **Pie (`y: 1410..1460`):** Texto discreto `SONOCODE • OFFLINE SOUND CARD`.

### 5.3 Síntesis de Audio desde la Banda Espectral (`SoundSynthesizer`)
Al leer la grilla `64 × 16` + duración `D` segundos (desde cámara o fallback de imagen):
- Cada columna dura `D / 64` segundos (con un límite mínimo/máximo razonable para mantener claridad).
- Para cada columna se toman las frecuencias activas (nivel > 0) y se sintetizan mediante **síntesis aditiva de senoides** (manteniendo continuidad de fase entre columnas y aplicando fundido cruzado suave en los bordes de cada ventana para eliminar clics).
- La salida se empaqueta como un archivo **WAV PCM 16-bit mono a 22,050 Hz** en memoria/caché temporal, listo para reproducir instantáneamente con `AndroidAudioPlayer`.

---

## 6. Servicios Específicos de Android (`Platforms/Android`)

- **`AndroidAudioProcessor`:**
  - Lee metadatos de duración vía `MediaMetadataRetriever`.
  - Decodifica muestras PCM mono (downsampled a 16 kHz) usando `MediaExtractor` + `MediaCodec` para alimentar `WaveformAnalyzer`.
  - Si el archivo original excede 600 KB, lo transcodifica localmente a AAC-LC (`.m4a`) usando `MediaCodec` + `MediaMuxer`.
- **`AndroidAudioPlayer`:**
  - Envoltorio sobre `Android.Media.MediaPlayer` que reproduce el archivo temporal extraído (`Audio Original`) o sintetizado (`WAV`) y publica eventos de estado y progreso cada 150 ms.
- **`AndroidGallerySaver`:**
  - Inserta el PNG en `MediaStore.Images.Media.ExternalContentUri` con `RelativePath = "Pictures/SonoCode"` (Android 10+), o en almacenamiento externo en versiones anteriores.
- **`CameraScanPage`:**
  - Captura de foto guiada con marco visual coincidente con la proporción de la banda espectral (o uso de cámara nativa con recorte asistido + detección de los 4 marcadores fiduciales en `SpectralBandCodec`).

---

## 7. Manejo de Errores y Casos Borde

- **Audio > 90s:** Bloqueo preventivo antes de procesar con mensaje explícito: *"El audio dura X segundos. El máximo permitido es 90 segundos."*
- **Archivo no legible o vacío:** Mensaje amigable indicando que el formato de audio no pudo decodificarse.
- **Imagen sin SonoCode válido:** Si no tiene chunk `sNDa` ni marcadores fiduciales reconocibles, informa *"No se detectó una tarjeta SonoCode en esta imagen."*
- **Permisos denegados:** Si el usuario rechaza el permiso de cámara, se muestra un mensaje explicativo con opción de reintentar o usar "Subir Imagen".
- **Limpieza de archivos temporales:** Los archivos temporales de audio extraídos/sintetizados se escriben en `FileSystem.CacheDirectory` y se limpian al cargar un nuevo audio.

---

## 8. Estrategia de Pruebas (`SonoCode.Tests`)

Todas las piezas críticas del motor se prueban de forma automatizada en Windows con `dotnet test`:
1. **Round-trip `PngAudioCodec`:** incrustar payload binario en PNG generado con SkiaSharp → leerlo de vuelta → verificar coincidencia byte-a-byte y detección de corrupción (hash alterado).
2. **Análisis + Síntesis (`WaveformAnalyzer` + `SoundSynthesizer`):** generar una señal senoidal conocida (ej. 440 Hz durante 3s) → analizar FFT → verificar que el pico espectral cae en la banda correspondiente a 440 Hz → sintetizar WAV válido con cabecera RIFF correcta.
3. **Round-trip Visual (`CardRenderer` → `SpectralBandCodec`):** renderizar tarjeta PNG completa → quitar el chunk `sNDa` (simulando screenshot/cámara) → localizar marcadores y decodificar la grilla `64×16` y duración → verificar recuperación fiel de la matriz espectral y duración.
4. **Validación de límites:** rechazar duraciones `> 90000 ms` y payloads vacíos.
