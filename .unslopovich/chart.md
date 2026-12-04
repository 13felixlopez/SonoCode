# Chart

Stack: .NET 9 MAUI (XAML + C#), SkiaSharp 3.116.1, CommunityToolkit.Mvvm 8.4.0
Platforms: Android (API 24+, target API 35, phones from 360dp wide)
Visits: on

## Top tasks
1. Subir un archivo de audio (máx. 90 segundos), pre-escucharlo y exportar/compartir su Tarjeta Sonora PNG 100% offline (`CreatePage.xaml`).
2. Subir una Tarjeta Sonora PNG o escanearla con la cámara y reproducir el audio 100% offline (`ScanPage.xaml`).

## Users and context
Usuarios de teléfonos Android operando con una sola mano (incluyendo pantallas angostas de 360dp y tamaños de fuente grandes), sin conexión a internet, buscando flujo inmediato de audio a imagen y de imagen a audio.

## Brand
- Color: Fondo oscuro `#0B1120` / `#0F172A`, acento primario cian `#22D3EE`, acento secundario violeta `#8B5CF6` (provenientes del logo oficial de SonoCode en `Resources/AppIcon/appicon.png`), éxito `#10B981`, error `#EF4444`.
- Type: Tipografía nativa del sistema Android (Roboto), tamaños adaptables a `font_scale`.
- Keep: El gradiente cian-violeta (`#22D3EE` → `#8B5CF6`) es identidad oficial del logo y de las ondas en las tarjetas generadas; navegación simple de 2 pestañas (`Crear` / `Escanear`) en `AppShell.xaml`.

## Accepted
- Dark-first UI (`UserAppTheme = AppTheme.Dark` en `App.xaml.cs`): decisión intencional de marca para resaltar la Tarjeta Sonora y las ondas luminosas, acordada con el usuario (2026-12-04).
- Insignia de modo en `ScanPage.xaml` ("AUDIO ORIGINAL (HD)" vs "MODO VISUAL (SÍNTESIS OFFLINE)"): requerida para comunicar honestamente si se decodificó el chunk PNG `sNDa` o la banda espectral visual (2026-12-04).

## Off limits
- `SonoCode.Core` (formato del chunk `sNDa`, geometría de los 4 marcadores fiduciales y grilla espectral `64×16`): no modificar desde revisiones de UI/UX.
- Flujo 100% offline sin backend ni base de datos externa.
