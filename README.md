# SonoCode

**SonoCode** es una aplicación Android desarrollada en **.NET 9 MAUI** que convierte cualquier audio o grabación de voz (hasta 6 segundos) en una **Tarjeta Sonora PNG y Código Óptico 2D (`SonoMatrix`) 100% offline** — sin servidores, sin internet y sin bases de datos externas.

---

## Características principales

- **100% Offline y Autocontenido:** Todo el audio viaja dentro de la propia imagen. No requiere conexión a internet ni nube.
- **Doble capa de recuperación de audio:**
  1. **Modo Audio Original HD (PNG sin pérdida):** Al compartir o subir el archivo PNG original, SonoCode lee el chunk personalizado `sNDa` y reproduce el audio original exacto en HD (M4A/AAC, MP3, WAV, OGG).
  2. **Modo Óptico con Cámara (`SonoMatrix` + `MELP-Lite v3`):** Al escanear con la cámara desde una **pantalla de PC, otro celular, papel impreso o un tatuaje en cualquier tono de piel**, SonoCode decodifica el audio directamente desde los píxeles de la imagen sin ningún archivo previo.
- **Grabación y Recorte Interactivo:** Graba directo desde el micrófono (máx. 6 s) o selecciona audios largos (> 6 s) con un selector de fragmento integrado.
- **Estilos Visuales:** Incluye **Stencil Tatuaje** (tinta negra pura sobre fondo blanco, 0 tonos de gris), **Medianoche**, **Papel** y **Neón**.
- **Control de ciclo de vida del audio:** El audio se pausa automáticamente al salir de la app o apagar la pantalla (sin reproducción no deseada en segundo plano).

---

## Arquitectura Técnica

```text
SonoCode.sln
├── src/
│   ├── SonoCode/               # App Android (.NET 9 MAUI, MVVM, SkiaSharp)
│   │   ├── Views/              # CreatePage, ScanPage
│   │   ├── ViewModels/         # CreateViewModel, ScanViewModel
│   │   └── Platforms/Android/  # AudioRecorder, AudioPlayer, AudioProcessor, GallerySaver
│   └── SonoCode.Core/          # Motor multiplataforma sin dependencias de UI
│       ├── Audio/
│       │   ├── LpcAudioCodec.cs      # Codec MELP-Lite v3 (LPC-10 + Delta + Deflate)
│       │   ├── WaveformAnalyzer.cs   # Análisis FFT y envolvente RMS
│       │   └── SoundSynthesizer.cs   # Síntesis WAV de respaldo (V1/V2)
│       └── Imaging/
│           ├── SonoMatrixCodec.cs    # Código 2D de tinta pura + Homografía 3x3
│           ├── ReedSolomonCodec.cs   # Corrección de errores GF(256) intercalada
│           ├── ImagePreprocessor.cs  # Corrección EXIF + filtrado anti-moiré
│           ├── PngAudioCodec.cs      # Chunk PNG sNDa para audio HD original
│           └── CardRenderer.cs       # Renderizado SkiaSharp de tarjetas y stencils
└── tests/
    └── SonoCode.Tests/         # 24 pruebas unitarias xUnit (cámara, piel, pantalla, RS, LPC)
```

### Cómo funciona la compresión y lectura óptica

1. **Codec `Opus` (`Concentus` / `OpusAudioCodec.cs`) + `Base45` (RFC 9285):**
   - Comprime hasta 6 segundos de voz/audio usando **Opus SILK/VoIP** (el mismo estándar de WhatsApp y Discord, con VBR y DTX) a **2.6–5.2 kbps** para voz prácticamente idéntica a la original, sin efecto robot.
   - Codifica el flujo binario en **Base45 Alphanumeric Mode (`SC1:...`)**, logrando máxima densidad dentro de un **QR estándar ISO** (`QRCoder`) con módulos en **cápsulas y puntos redondeados** aptos para tatuaje.
2. **Escáner en Vivo con Google ML Kit (`BarcodeScanning.Native.Maui`) + `ZXing.Net`:**
   - Al tocar **Usar cámara**, se abre un visor en vivo que detecta y reproduce el QR en **~50 ms** desde pantallas de PC, papel o piel, sin necesidad de tomar foto manual.
   - `Subir PNG` soporta tanto el chunk `sNDa` (audio original HD) como la decodificación visual de capturas/fotos (`ZXing.Net`) y compatibilidad hacia atrás con `SonoMatrix` (`MBE-LPC v4`).
3. **Mejora de claridad on-device con `Microsoft.ML.OnnxRuntime` (`OnnxAudioEnhancer.cs`):**
   - Pipeline local (cero subidas a servidores): si hay un modelo ONNX local en `models/voice_enhance.onnx`, ejecuta inferencia neuronal en el dispositivo; y siempre aplica un post-procesador vocal de estudio (presencia + compresión suave) 100% offline.

---

## Requisitos y Compilación

- **.NET 9 SDK** con carga de trabajo `maui-android`
- **Visual Studio 2022 (17.12+)** o CLI `dotnet`
- **Android SDK API 35** (dispositivo físico Android 7.0+ / API 24+)

### Ejecutar pruebas unitarias

```bash
dotnet test tests/SonoCode.Tests/SonoCode.Tests.csproj
```

### Compilar para Android (Debug ARM64)

```bash
dotnet build src/SonoCode/SonoCode.csproj -c Debug
```

> **Nota para Visual Studio en dispositivos Samsung (Android 14/15):** `SonoCode.csproj` usa `EmbedAssembliesIntoApk=true` con `RuntimeIdentifier=android-arm64` en Debug para evitar desconexiones del Mono Soft Debugger manteniendo despliegues rápidos. También puedes usar `Ctrl + F5` (*Iniciar sin depurar*) para pruebas aún más rápidas.

---

## Licencia

Ver el archivo [LICENSE](LICENSE).
