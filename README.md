# SonoCode

**SonoCode** es una aplicación Android desarrollada en **.NET 9 MAUI** que convierte cualquier audio o grabación de voz (hasta 60 segundos) en un **código QR minimalista, tatuable y escaneable** capaz de reproducir el audio original en alta definición.

---

## Descargar APK

Puedes descargar la última versión estable directamente desde la sección de [Releases de GitHub](https://github.com/13felixlopez/SonoCode/releases/latest).

La aplicación incluye **comprobación automática de actualizaciones** desde GitHub Releases (y también puedes comprobar manualmente tocando la insignia superior en la app).

---

## Características principales

- **QR Tatuable minimalista (`29×29`, corrección de errores nivel H — 30%):** diseñado con cápsulas redondeadas y alto contraste para facilitar tanto el tatuaje en cualquier tono de piel como el escaneo instantáneo desde pantallas o papel.
- **Audio Original HD cifrado de extremo a extremo:** cada audio se cifra en el dispositivo con **AES-128-GCM** antes de sincronizarse; la llave de descifrado vive únicamente dentro del código QR.
- **Caché local offline:** una vez escaneado o creado en un dispositivo, el audio queda almacenado localmente para reproducirse sin conexión.
- **Escáner en vivo instantáneo:** impulsado por Google ML Kit para detectar y reproducir códigos al instante sin tomar fotos manuales.
- **Grabación y recorte interactivo:** graba desde el micrófono o selecciona fragmentos de hasta 60 segundos desde archivos MP3, M4A, WAV u OGG.
- **Múltiples estilos:** *Stencil Tatuaje*, *Medianoche*, *Papel* y *Neón*, además de modo **QR Directo** 100% sin nube (Opus).
- **Control inteligente de reproducción:** el audio se pausa automáticamente al salir de la aplicación o bloquear la pantalla.

---

## Arquitectura del proyecto

```text
SonoCode.sln
├── src/
│   ├── SonoCode/               # App Android (.NET 9 MAUI, MVVM, SkiaSharp, ML Kit)
│   │   ├── Views/              # CreatePage, ScanPage
│   │   ├── ViewModels/         # CreateViewModel, ScanViewModel
│   │   └── Platforms/Android/  # Audio, Galería, Bóveda cifrada y Actualizador
│   └── SonoCode.Core/          # Motor multiplataforma de audio, cifrado e imagen
│       ├── Audio/              # Cifrado AES-GCM, Opus, análisis espectral
│       └── Imaging/            # Renderizado de tarjetas, QR Base45, decodificación
└── tests/
    └── SonoCode.Tests/         # Pruebas unitarias xUnit
```

---

## Requisitos para compilar desde el código fuente

- **.NET 9 SDK** con carga de trabajo `maui-android`
- **Visual Studio 2022 (17.12+)** o CLI `dotnet`
- **Android SDK API 35** (Android 7.0+ / API 24+)

### Ejecutar pruebas unitarias

```bash
dotnet test tests/SonoCode.Tests/SonoCode.Tests.csproj
```

### Compilar APK Release (ARM64)

```bash
dotnet publish src/SonoCode/SonoCode.csproj -f net9.0-android -c Release -p:AndroidPackageFormat=apk
```

---

## Licencia

Ver el archivo [LICENSE](LICENSE).
