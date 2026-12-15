# APRS Station 2.0

Estación APRS para Windows x64: recibe por radio, funciona como iGate y digipeater, muestra todo en un mapa 2D y en un Visor 3D, y conserva el historial en tu equipo. Transmite solo si vos lo habilitás.

**[Descargar 2.0.1](https://github.com/cx4dpg-hash/APRS-Station-Open/releases/latest)** · **[Manual de usuario](https://cx4dpg-hash.github.io/APRS-Station-Open/Manual.html)** · [Funcionalidades](#funcionalidades) · [Instalación](#instalación) · [Seguridad de transmisión](#seguridad-de-transmisión) · [Licencia](#licencia)

![Mapa con estaciones, enlaces de radio y recorridos](docs/img/mapa.jpg)

## Galería

| Ficha de estación y recorrido | Visor 3D |
|---|---|
| [![Ficha de estación y recorrido](docs/img/mapa-ficha.jpg)](docs/img/mapa-ficha.jpg) | [![Globo de demostración en el Visor 3D](docs/img/visor3d.jpg)](docs/img/visor3d.jpg) |
| **Registro** | **Mensajes** |
| [![Registro de actividad](docs/img/registro.png)](docs/img/registro.png) | [![Conversación con acuses](docs/img/mensajes.png)](docs/img/mensajes.png) |
| **Vista Estación con meteorología** | **Configuración de transmisión** |
| [![Detalle de una estación meteorológica](docs/img/estacion.png)](docs/img/estacion.png) | [![Límites y habilitación de transmisión](docs/img/transmision.png)](docs/img/transmision.png) |

<sub>Capturas de la interfaz 2.0.1 en una instancia aislada: los indicativos, las posiciones y los mensajes son inventados. Mapa © colaboradores de OpenStreetMap.</sub>

## Funcionalidades

### Recepción, iGate y digipeater
- Recepción por radio con Dire Wolf (incluido), con entrada ASIO, WinMM o WASAPI, o desde un TNC KISS.
- Conexión APRS-IS: iGate de radio a Internet, filtro y reenvío opcional de mensajes a estaciones locales (apagado de fábrica).
- Digipeater opcional (Fill-in o Regional), con indicativos excluidos y escucha de canal libre.
- Perfiles de estación: monitor, iGate (también solo recepción), digipeater, tracker o estación bidireccional.
- Ubicación fija o por GPS NMEA.
- Envío opcional de lo oído por radio a PSK Reporter (apagado de fábrica).

### Transmisión y balizas
- Balizas de posición, estado u objeto, por radio o por Internet, con intervalos separados.
- PTT por puerto serie (RTS/DTR) o VOX.
- Confirmación externa: distingue lo emitido de lo que otro iGate efectivamente recibió.

### Mapa
- Estaciones con símbolos APRS, búsqueda, capas, filtros por antigüedad y por origen de la evidencia, y medición de distancias.
- Enlaces de recepción y transmisión dibujados solo cuando hay evidencia; los tramos no comprobados se rotulan.
- Recorridos del período, recorrido completo de una estación y recorridos guardados sin vencimiento.
- Cobertura observada y récords de distancia.
- Mapa base OpenStreetMap u oscuro; satélite con una credencial propia de Cesium Ion.

### Registro y estadísticas
- Historial unificado de lo recibido, transmitido, reenviado y ocurrido, en vivo o histórico.
- Filtros por evento, origen, tipo, estado e indicativo; detalle con la trama APRS y eventos relacionados.
- Estadísticas por día, semana o mes y exportación CSV.
- Vista Estación: actividad, rutas, posición, telemetría, equipo (Mic-E), meteorología y gráficos de 24 horas o 7 días.

### Comunicaciones
- Mensajes con acuse (ACK) y reintentos, por APRS-IS o por radio.
- CQ por grupos y boletines, siempre con confirmación.
- Libro de guardia: QSO desde una conversación, exportación ADIF y subida opcional a QRZ Logbook con confirmación.

### Visor 3D
- Recorridos en tres dimensiones con altitud o velocidad por color, reproducción y seguimiento en vivo.
- Modelos de vehículos y de globo, telemetría, recepciones y gráficos.
- Relieve y satélite con credencial propia de Cesium Ion; sin ella se ve un mapa básico.
- Nubosidad regional con datos GOES-East de NOAA (en evaluación; solo América y el océano cercano).

### Datos, respaldos y mantenimiento
- Los datos quedan en tu equipo; las credenciales se cifran con Windows.
- Respaldos automáticos y manuales, con verificación y restauración.
- Actualizaciones firmadas desde la aplicación, con respaldo previo y vuelta atrás si fallan.
- Alertas, monitor del motor y exportación de diagnóstico.
- Inicio con Windows y funcionamiento desde la bandeja.

### Límites conocidos
No controla el PTT por CAT ni CM108, no transmite por TNC KISS, no emite REJ, no mide RSSI ni SNR y solo tiene tema oscuro.

## Requisitos
- Windows 10 u 11 de 64 bits. No hace falta instalar .NET ni Dire Wolf.
- Microsoft Edge WebView2 Runtime para el mapa y el Visor 3D (incluido en Windows 11).
- Para recibir por radio: un receptor con interfaz de audio o un TNC KISS.
- Para APRS-IS: indicativo y passcode.
- Para transmitir: licencia de radioaficionado vigente, salida de audio y PTT.

## Instalación
1. Descargá `AprsStation-2.0-Setup.exe` desde [Releases](https://github.com/cx4dpg-hash/APRS-Station-Open/releases/latest) y compará su SHA-256 con `SHA256SUMS.txt`.
2. Ejecutalo. Se instala para tu usuario, sin permisos de administrador. No tiene firma de editor, así que Windows SmartScreen puede advertir.
3. Abrí **Configuración**, creá tu perfil (indicativo, ubicación y radio) y pulsá **Iniciar**.

La guía completa está en el [manual](https://cx4dpg-hash.github.io/APRS-Station-Open/Manual.html). El [archivo HTML original](docs/Manual.html) también se puede descargar y abrir sin conexión, y la aplicación lo trae incorporado.

## Seguridad de transmisión
- La transmisión por RF **requiere licencia de radioaficionado vigente**. El programa no la verifica: la responsabilidad es del operador.
- Viene apagada. El indicador **TX** está siempre visible.
- La habilitación **persiste**: después de encenderla, sigue activa al reiniciar la aplicación o el equipo. Apagala si no querés que transmita.
- Protecciones de fábrica: canal libre y 5 s de silencio, 10 s como máximo por transmisión, 30 s entre emisiones y 30 por hora. El digipeater viene desactivado.
- Las pruebas de PTT pueden emitir portadora. Probá con carga fantasma o en una frecuencia adecuada.

## Compilar

Windows 10/11 x64, Git y Windows PowerShell 5.1:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build\prepare.ps1
```

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build\make-dist.ps1
```

Este repositorio publica el código de la versión distribuida. Las pruebas automáticas y la documentación interna de desarrollo no están incluidas.

## Licencia

El código propio se publica con licencia [MIT](LICENSE). Los componentes de terceros (entre ellos Dire Wolf, GPL v2) conservan sus propias licencias: ver [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Desarrollado por CX4DPG, con asistencia de ChatGPT (OpenAI) y Claude (Anthropic). Sugerencias y soporte: cx4dpg@gmail.com.
