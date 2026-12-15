# Cambios en mGBA

La carpeta `mgba` es [mGBA](https://github.com/mgba-emu/mgba) (MPL 2.0), rama `master`, commit `55a55b1`, sin sus ROMs de prueba (`cinema/`).

| Archivo | Cambio |
| --- | --- |
| `src/platform/asobi/asobicore.c` | Nuevo. API en C para la app .NET (`asobicore.dll`): registra las lecturas de la ROM y las letras que se pintan. |
| `include/mgba/internal/gba/text-trace.h`, `src/gba/extra/text-trace.c` | Nuevos. Traza opcional de memoria, DMA y llamadas a la BIOS. |
| `include/mgba/internal/gba/gba.h`, `src/gba/gba.c`, `src/gba/dma.c`, `src/gba/bios.c`, `src/gba/CMakeLists.txt` | Enganchan la traza. Sin activarla, el núcleo se comporta como el original. |
| `src/platform/sdl/main.c`, `src/platform/sdl/sdl-events.c`, `src/platform/headless-main.c` | Opciones `--asobi-trace` y `--asobi-window`; en `mgba-headless`, además `-F`, `-P`, `-D` y `-T`. |

## Compilar

En la consola MSYS2 MINGW64:

```sh
pacman -S --needed base-devel ${MINGW_PACKAGE_PREFIX}-{cmake,gcc,pkgconf,SDL2,libzip,libpng,zlib,libepoxy,lua54}
sh app/compilar-nucleo.sh
```

Deja `asobicore.dll` en `app/AsobiGO.App/native`.
