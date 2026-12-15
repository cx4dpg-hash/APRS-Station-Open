# Componentes de terceros

| Componente | Versión fijada | Uso | Licencia / fuente |
|---|---|---|---|
| .NET SDK / runtime | 10.0.403 / 10.0.14 | Compilación local / runtime portable | MIT y avisos de terceros incluidos por Microsoft; SDK no versionado |
| NAudio.Asio / NAudio.Core | 2.2.1 | Interoperabilidad ASIO | lib/naudio/LICENSE-NAudio.txt; https://github.com/naudio/NAudio |
| Dire Wolf | distribución 1.8.1, commit a231971 (idéntica a la publicación oficial) | Procesos direwolf, gen_packets y atest | GPL v2: vendor/direwolf/LICENSE-DireWolf.txt. Código fuente correspondiente en vendor/direwolf/direwolf-1.8.1-src.tar.gz y en el instalador; https://github.com/wb2osz/direwolf |
| Modelos 3D de vehículos y partes del globo | descargados 26/11/2026 | Visor 3D | CC BY 4.0; src/AprsStation.App/viewer3d/models/LICENCIAS.md |
| Microsoft Rocketbox (un avatar) | Male_Adult_08 | Peatón del Visor 3D | MIT; mismo archivo de licencias |
| PureHDF | 2.2.0 | Lectura de los datos satelitales de la meteorología | MIT; lib/purehdf/README.md; https://github.com/Apollo3zehn/PureHDF |
| Datos NOAA GOES-East (programa NODD) | descarga en uso | Meteorología del Visor 3D; no se redistribuyen con la aplicación | Uso libre con atribución, sin sugerir respaldo; https://registry.opendata.aws/noaa-goes/ |
| SQLite de Windows | provista por el sistema | winsqlite3.dll por P/Invoke | No se redistribuye una DLL propia |
| CesiumJS | 1.146.0 | Mapa 2D y Visor 3D (`viewer3d/cesium`) | Apache 2.0 con componentes de terceros: src/AprsStation.App/viewer3d/cesium/LICENSE.md (distribuido); https://github.com/CesiumGS/cesium |
| Microsoft Edge WebView2 SDK | 1.0.3240.44 (paquete NuGet oficial) | Contenedor del mapa y del visor | lib/webview2/LICENSE.txt y NOTICE.txt (distribuidos); procedencia en lib/webview2/README.md |
| aprs-deviceid (OH7LZB y colaboradores): identificadores Mic-E | consultado 01/12/2026 | Nombres de equipos en `MicEInfo.cs` | CC BY-SA 2.0; https://github.com/aprsorg/aprs-deviceid |
| Teselas de OpenStreetMap (`tile.openstreetmap.org`) | servicio en línea | Mapa base 2D/3D; no se redistribuyen | Datos © colaboradores de OpenStreetMap (ODbL); https://www.openstreetmap.org/copyright; [política de uso](https://operations.osmfoundation.org/policies/tiles/) |
| Servicio Cesium Ion (`api.cesium.com`) | servicio en línea | Satélite y relieve, solo con la credencial propia del operador; no se redistribuyen datos | https://cesium.com/legal/terms-of-service/ y las condiciones de cada proveedor de datos |
| aprs.fi symbol set (OH7LZB), modificado | commit f2286a9 | Símbolos APRS | Solo las celdas con licencia declarada; el resto, dibujos propios. assets/aprs-symbols/CREDITOS.md y COPYRIGHT.md |

build/dependencies.json identifica exactamente los archivos distribuidos mediante SHA-256 y el SDK mediante SHA-512 oficial. La entrega copia licencias y avisos del SDK, NAudio, PureHDF y Dire Wolf. Los ejecutables de Dire Wolf se conservan como dependencia fijada: compilar APRS Station no reconstruye Dire Wolf ni NAudio. Para redistribución a terceros, conservar las licencias y comprobar la disponibilidad del código fuente correspondiente de los componentes aplicables.

El código propio de APRS Station se publica con licencia MIT (ver [LICENSE](LICENSE)). La licencia MIT no se extiende a los componentes de terceros de esta tabla, que conservan la suya.
