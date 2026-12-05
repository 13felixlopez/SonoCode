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

1. **Codec `MBE-LPC v4` (`LpcAudioCodec.cs`):**
   - Comprime el audio a ultra-bajo bitrate usando **LPC de orden 10** (5 formantes vocales en *Log Area Ratios*), **Cuantización Vectorial Adaptativa por K-Means++**, filtro paso-altos 70 Hz anti-ruido de micrófono, excitación **Multi-Band Excitation (MBE) con fase cuadrática de Schroeder** (normalizada en RMS = 1.0) y post-filtro perceptual de formantes **G.729 con compensación de inclinación espectral**.
   - Aplica **transposición de canales + codificación diferencial temporal (delta) + compresión de entropía Deflate**, manteniendo el código 2D ultra-limpio (`32×32` a `64×64`) con máxima claridad vocal.
2. **Corrección de errores `Reed-Solomon GF(256)` (`ReedSolomonCodec.cs`):**
   - Bloques intercalados con 20 bytes de paridad por bloque (corrige hasta 10 bytes dañados por bloque ante reflejos, sombras o imperfecciones de la piel).
3. **Código 2D `SonoMatrix` (`SonoMatrixCodec.cs`):**
   - 100% binario (tinta sólida pura, sin tonos de gris) con grilla ultra-limpia y adaptativa (`32×32`, `40×40`, `48×48`, `56×56` o `64×64`).
   - Módulos en **puntos y cápsulas redondeadas** (más limpios para tatuar) y 4 marcadores QR `1:1:3:1:1`.
   - Escáner con corrección **EXIF**, **binarización adaptativa local (imagen integral)** para cualquier tono de piel, **homografía proyectiva 3×3 exacta (DLT)** y muestreo ponderado de 5 puntos.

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
