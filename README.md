# SonoCode

**SonoCode** es una aplicación Android desarrollada en **.NET 9 MAUI** que convierte cualquier audio o grabación de voz (hasta 60 segundos) en un **QR Tatuable ultra-simple (`29×29`, corrección de errores nivel H 30%)** con **audio 100% original HD cifrado con AES-128-GCM**, sincronizado con **Supabase Storage (100% gratis, sin tarjeta de crédito)** y con **caché local 100% offline**.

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

1. **Codec Neuronal `SNAC 24 kHz` (`SnacOnnxAudioCodec.cs` + `SnacTokenPacker.cs`) — 0.98 kbps (~123 B/s):**
   - Usa **`Microsoft.ML.OnnxRuntime`** en el teléfono con los modelos públicos INT8 de `onnx-community/snac_24khz-ONNX` (licencia MIT, descarga única de ~53 MB con el botón **Activar IA** → luego **100% offline para siempre**, cero subidas a servidores).
   - Empaqueta tokens discretos multi-escala de 12 bits en Base45 (`SC2:...`), logrando **hasta 12 segundos de audio a 24 kHz en un QR mucho más simple y con menos cuadros**.
2. **Codec `Opus` (`Concentus` / `OpusAudioCodec.cs`) + `Base45` (Fallback 100% offline inmediato):**
   - Si todavía no se activó la IA SNAC, usa **Opus SILK/VoIP** (`SC1:...`) sin requerir descarga previa.
3. **Escáner en Vivo con Google ML Kit (`BarcodeScanning.Native.Maui`) + `ZXing.Net`:**
   - Al tocar **Usar cámara**, se abre un visor en vivo que detecta y reproduce tanto códigos **`SC2:` (IA SNAC 24kHz)** como **`SC1:` (Opus)** en **~50 ms** desde pantallas de PC, papel o piel.

---

## Configurar Supabase Storage (100% gratis, sin tarjeta de crédito)

Para que **otros celulares** puedan escanear tu tatuaje QR `29×29` por primera vez y descargar el audio original HD cifrado (quedando en caché offline para siempre):

1. Crea una cuenta gratuita en [supabase.com](https://supabase.com) (no pide tarjeta de crédito, incluye **1 GB gratis** ≈ 3,000 audios).
2. Ve a **Storage → New bucket**, nómbralo **`sonocode`** y activa **Public bucket**.
3. En **Storage → Policies** (o **SQL Editor**), agrega estas políticas para permitir subir y leer únicamente archivos cifrados `.enc`:

```sql
create policy "Allow public read sonocode"
on storage.objects for select
to public
using (bucket_id = 'sonocode' and name ~ '^[a-f0-9]{16}\.enc$');

create policy "Allow anon upload sonocode"
on storage.objects for insert
to anon
with check (bucket_id = 'sonocode' and name ~ '^[a-f0-9]{16}\.enc$');
```

4. Copia tu **Project URL** y tu **anon public key** desde **Project Settings → API**, abre **SonoCode → Crear**, toca el botón **Supabase** arriba a la derecha y pégalos.

> **Privacidad Zero-Knowledge:** El audio se cifra en el teléfono con **AES-128-GCM** antes de subirlo. La clave de descifrado **nunca se guarda en Supabase**; vive únicamente dentro del QR tatuado.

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
