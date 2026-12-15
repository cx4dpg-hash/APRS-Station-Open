# Símbolos APRS: aprs.fi high-resolution symbol set

Las hojas `aprs-symbols-64-0.png` (tabla primaria), `aprs-symbols-64-1.png` (tabla alternativa) y `aprs-symbols-64-2.png` (caracteres de overlay) provienen de
**https://github.com/hessu/aprs-symbols** (commit `f2286a9cd43eb6ba4501250b4c39fff111e3796c`), de Heikki Hannikainen, OH7LZB, publicadas para el uso libre de cualquier aplicación APRS.
**Están modificadas:** solo se conservan las celdas con licencia declarada y el resto son dibujos propios (ver `COPYRIGHT.md`). Cada hoja es una cuadrícula de 16 columnas × 6 filas de celdas de 64 × 64 px; el símbolo con código ASCII `c` (33-126) ocupa la celda `c - 33` (columna `(c-33) % 16`, fila `(c-33) / 16`).

La licencia NO es única: cada símbolo conservado tiene su propio origen y condiciones (CC BY-SA 2.0, dominio público, CC BY o CC BY-SA). No se distribuyen logotipos de marcas ni símbolos de licencia desconocida. El detalle por símbolo está en `COPYRIGHT.md` y el texto del autor en `README-upstream.md`.
Siguiendo su petición se indica la fuente: http://github.com/hessu/aprs-symbols/. Quien redistribuya esta aplicación debe conservar estos tres archivos y respetar las condiciones de los símbolos con licencia CC BY y CC BY-SA.

Uso en la aplicación: `SymbolArt` (mapa del Resumen). El círculo genérico se reserva para los paquetes cuyo símbolo falta o no es válido.
