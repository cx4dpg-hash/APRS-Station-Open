# APRS Station 2.0

Estación APRS para Windows x64: recepción por radio (Dire Wolf), conexión APRS-IS e iGate, digipeater opcional, registro de actividad, mensajería, libro de guardia y cartografía con CesiumJS (mapa 2D y Visor 3D).

Desarrollado por CX4DPG, con asistencia de ChatGPT (OpenAI) y Claude (Anthropic). Sugerencias y soporte: cx4dpg@gmail.com.

## Instalar

Descargue el instalador desde [Releases](../../releases) y compruebe su SHA-256. El instalador no lleva firma de código, así que Windows puede mostrar una advertencia. El [manual de usuario](docs/Manual.html) explica la puesta en marcha.

Transmitir es siempre una habilitación explícita del operador y requiere licencia de radioaficionado.

## Compilar

Windows 10/11 x64, Git y Windows PowerShell 5.1:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build\prepare.ps1
```

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build\make-dist.ps1
```

Este repositorio publica el código de la versión distribuida. Las pruebas automáticas y la documentación interna de desarrollo no están incluidas.

## Licencias

El código propio se publica con licencia [MIT](LICENSE). Los componentes de terceros conservan sus propias licencias, que no cambian por estar aquí: ver [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
