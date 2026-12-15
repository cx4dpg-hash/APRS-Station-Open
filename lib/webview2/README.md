# WebView2 (visor 3D integrado)

Binarios de Microsoft Edge WebView2 SDK **1.0.3240.44**, firmados por Microsoft Corporation, que usa el visor 3D (`src/AprsStation.App/Viewer3DControl.cs`):

| Archivo | SHA-256 |
|---|---|
| `Microsoft.Web.WebView2.Core.dll` | `7c269af2b6ff690bcb65d7812db82843112b9bc0dcdf5b304e99255996a8c1b4` |
| `Microsoft.Web.WebView2.WinForms.dll` | `4f5d619636a3121bf5f35cc5d1111196be62ae2ef568318cd07b9c02c3f7a3b9` |
| `WebView2Loader.dll` (x64) | `1f278b330448cefccfbc2691fae525b9dfd47e4768f1286857e45ea0df07ff3f` |

**Procedencia.** Paquete NuGet oficial `Microsoft.Web.WebView2` **1.0.3240.44** (<https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.3240.44>), SHA-256 del `.nupkg` `8a8841b6d78c40010d7340287fd55e1355c717568aca7abcc3a14a86280babf7`. Comprobado el 14/12/2026: las tres DLL son idénticas, byte a byte, a las del paquete (`lib_manual/netcoreapp3.0` o `lib/net462` para las administradas y `runtimes/win-x64/native` para el cargador). Sus huellas se verifican en `build/dependencies.json`. Licencia y avisos: [LICENSE.txt](LICENSE.txt) y [NOTICE.txt](NOTICE.txt), copiados del paquete y distribuidos con la aplicación.

**Requisito del equipo.** Además de estos archivos hace falta el *Microsoft Edge WebView2 Runtime* (componente de Windows 11 / Microsoft Edge; no se incluye en el instalador). Sin él, el botón «Visor 3D» muestra el motivo y el resto de la aplicación no se ve afectada.
