#!/bin/sh
# Compila mgba/ y deja asobicore.dll en app/AsobiGO.App/native. Ejecutar en la consola MSYS2 MINGW64:
#   pacman -S --needed base-devel ${MINGW_PACKAGE_PREFIX}-{cmake,gcc,pkgconf,SDL2,libzip,libpng,zlib,libepoxy,lua54}
set -e
cd "$(dirname "$0")/../mgba"
M=$(pwd); L=$MINGW_PREFIX/lib
mkdir -p build; cd build
cmake .. -G "MSYS Makefiles" -DBUILD_QT=OFF -DBUILD_SDL=ON -DBUILD_HEADLESS=ON -DUSE_FFMPEG=OFF -DUSE_FREETYPE=OFF -DBUILD_SHARED=OFF -DBUILD_STATIC=ON -DUSE_LUA=5.4 -DCMAKE_BUILD_TYPE=RelWithDebInfo
make -j"$(nproc)"
cc -shared -O3 -flto -std=c11 -DBUILD_STATIC -DM_CORE_GB -DM_CORE_GBA -DENABLE_VFS -DENABLE_VFS_FD -DENABLE_DIRECTORIES -DENABLE_DEBUGGERS \
  -DENABLE_SCRIPTING -DUSE_LUA -DUSE_ZLIB -DUSE_PNG -DUSE_LIBZIP -DUSE_SQLITE3 -DUSE_LZMA -DUSE_EPOXY -DBUILD_GL -D_GNU_SOURCE \
  -I"$M/build/include" -I"$M/src" -I"$M/include" -I"$MINGW_PREFIX/include/lua5.4" \
  "$M/src/platform/asobi/asobicore.c" -o "$M/../app/AsobiGO.App/native/asobicore.dll" libmgba.a -lopengl32 -lglu32 \
  "$L/libpng.dll.a" "$L/libzip.dll.a" "$L/libz.dll.a" "$L/libepoxy.dll.a" "$L/libsqlite3.dll.a" "$L/liblua5.4.dll.a" \
  -lws2_32 -lshlwapi -lm -lkernel32 -luser32 -lgdi32 -lshell32 -lole32 -luuid -ladvapi32
echo "asobicore.dll listo"
