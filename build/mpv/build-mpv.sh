#!/usr/bin/env bash
# Builds a trimmed, static mpv.exe for 64-bit Windows, cross-compiled on Linux with MinGW-w64.
#
# It keeps only what Loopscape uses (wallpaper/Loopscape/Mpv.cs):
#   - H.264, HEVC and AV1 in MP4, decoded on the graphics chip through D3D11VA (DXVA2 as a fallback) or on the CPU
#     (FFmpeg's decoders, dav1d for AV1)
#   - the d3d11 video output (gpu and gpu-next), with OpenGL kept as mpv's own fallback, and LittleCMS for colour
#     management, as in the full build
#   - the lavfi filters of the fade-in and crossfade (movie, scale, crop, format, blend, hwdownload, setpts), and the
#     JPEG, PNG and BMP decoders for static.jpg, which is a copy of the Windows wallpaper in whatever format it has
#   - the JSON IPC pipe Loopscape drives it through
#   - Lua (LuaJIT), so options that belong to mpv's built-in scripts, such as Loopscape's --no-osc or a user's
#     --script-opts in mpvArgs, still exist: without it mpv stops at startup with "option not found"
# Left out: audio output, JavaScript, network streams, discs, subtitle charset detection, screenshots, Vulkan and
# every other codec and format.
#
# Usage: build-mpv.sh <work dir> [step...]   steps: fetch deps ffmpeg mpv package (default: all, in that order)
# Needs: mingw-w64 (posix threads), meson, ninja, cmake, nasm, pkg-config, git, python3, 7z, xz.
# The result is <work dir>/out/mpv.exe. The package step puts it in mpv-loopscape-<mpv version>.7z with a list of
# the versions it was built from, and writes the matching source archive, which the GPL asks us to offer with it.
set -euo pipefail

W=$(realpath -m "${1:?usage: build-mpv.sh <work dir> [step...]}"); shift
STEPS=${*:-fetch deps ffmpeg mpv package}
S=$W/src P=$W/prefix L=$W/logs T=x86_64-w64-mingw32
mkdir -p "$S" "$P/lib/pkgconfig" "$L" "$W/out"

# Versions. GitHub mirrors only, because code.videolan.org isn't reachable from every build machine.
MPV=v0.42.0 FFMPEG=n9.1 LIBPLACEBO=v7.387.0 DAV1D=1.5.5 LIBASS=0.17.5 FREETYPE=VER-2-15-0 FRIBIDI=v1.0.18
HARFBUZZ=15.2.0 SHADERC=v2026.4 SPIRV_CROSS=vulkan-sdk-1.4.363.0 ZLIB=v1.3.1 LCMS2=lcms2.20
LUAJIT=b82d612fe6d4d9901e63cb9fb9d7ddd201b03180   # LuaJIT 2.1 has no release tags: a commit on its v2.1 branch

export PKG_CONFIG_LIBDIR=$P/lib/pkgconfig PKG_CONFIG_PATH= PKG_CONFIG_SYSROOT_DIR=
FLAGS="-O2 -ffunction-sections -fdata-sections"

cat > "$W/cross.meson" <<EOF
[binaries]
c = '$T-gcc-posix'
cpp = '$T-g++-posix'
ar = '$T-ar'
strip = '$T-strip'
windres = '$T-windres'
dlltool = '$T-dlltool'
pkg-config = 'pkg-config'
nasm = 'nasm'
[host_machine]
system = 'windows'
cpu_family = 'x86_64'
cpu = 'x86_64'
endian = 'little'
[built-in options]
c_args = ['-O2', '-ffunction-sections', '-fdata-sections']
cpp_args = ['-O2', '-ffunction-sections', '-fdata-sections']
c_link_args = ['-static', '-Wl,--gc-sections']
cpp_link_args = ['-static', '-Wl,--gc-sections']
EOF
cat > "$W/cross.cmake" <<EOF
set(CMAKE_SYSTEM_NAME Windows)
set(CMAKE_SYSTEM_PROCESSOR x86_64)
set(CMAKE_C_COMPILER $T-gcc-posix)
set(CMAKE_CXX_COMPILER $T-g++-posix)
set(CMAKE_RC_COMPILER $T-windres)
set(CMAKE_FIND_ROOT_PATH /usr/$T $P)
set(CMAKE_FIND_ROOT_PATH_MODE_PROGRAM NEVER)
set(CMAKE_FIND_ROOT_PATH_MODE_LIBRARY ONLY)
set(CMAKE_FIND_ROOT_PATH_MODE_INCLUDE ONLY)
EOF
MESON="--cross-file $W/cross.meson --prefix $P --libdir lib --buildtype release --default-library static -Dstrip=false"
CMAKE="-G Ninja -DCMAKE_TOOLCHAIN_FILE=$W/cross.cmake -DCMAKE_BUILD_TYPE=Release -DCMAKE_INSTALL_PREFIX=$P"

# Runs a step's commands with their output in logs/<name>.log, and shows the end of the log if it fails.
run() { local name=$1; shift; echo "== $name"; if ! ( set -e; "$@" ) > "$L/$name.log" 2>&1; then tail -30 "$L/$name.log"; exit 1; fi; }

clone() {  # clone <owner/repo> <tag> <dir>
  [ -d "$S/$3" ] || git -c advice.detachedHead=false clone -q --depth 1 -b "$2" "https://github.com/$1" "$S/$3"
}
fetch_commit() {  # fetch_commit <owner/repo> <commit> <dir>: for the exact revisions shaderc's DEPS file pins
  [ -d "$S/$3/.git" ] && return
  mkdir -p "$S/$3"; git -C "$S/$3" init -q; git -C "$S/$3" remote add origin "https://github.com/$1"
  git -C "$S/$3" fetch -q --depth 1 origin "$2"; git -C "$S/$3" -c advice.detachedHead=false checkout -q FETCH_HEAD
}

fetch() {
  clone mpv-player/mpv $MPV mpv
  clone FFmpeg/FFmpeg $FFMPEG ffmpeg
  clone haasn/libplacebo $LIBPLACEBO libplacebo
  git -C "$S/libplacebo" submodule update -q --init --depth 1 3rdparty/glad 3rdparty/jinja 3rdparty/markupsafe \
      3rdparty/Vulkan-Headers 3rdparty/fast_float
  clone videolan/dav1d $DAV1D dav1d
  clone libass/libass $LIBASS libass
  clone freetype/freetype $FREETYPE freetype
  clone fribidi/fribidi $FRIBIDI fribidi
  clone harfbuzz/harfbuzz $HARFBUZZ harfbuzz
  clone madler/zlib $ZLIB zlib
  clone mm2/Little-CMS $LCMS2 lcms2
  fetch_commit LuaJIT/LuaJIT $LUAJIT luajit
  clone google/shaderc $SHADERC shaderc
  rev() { grep "'$1_revision'" "$S/shaderc/DEPS" | cut -d"'" -f4; }
  fetch_commit KhronosGroup/glslang "$(rev glslang)" shaderc/third_party/glslang
  fetch_commit KhronosGroup/SPIRV-Tools "$(rev spirv_tools)" shaderc/third_party/spirv-tools
  fetch_commit KhronosGroup/SPIRV-Headers "$(rev spirv_headers)" shaderc/third_party/spirv-headers
  clone KhronosGroup/SPIRV-Cross $SPIRV_CROSS spirv-cross
}

# Writes a pkg-config file. Static C++ libraries name libstdc++.a by file: given -lstdc++, meson picks the import
# library of libstdc++-6.dll, and mpv.exe would then need that DLL next to it.
pc() {  # pc <name> <libs>
  printf 'prefix=%s\nlibdir=${prefix}/lib\nincludedir=${prefix}/include\nName: %s\nDescription: %s\nVersion: 0\nLibs: -L${libdir} %s\nCflags: -I${includedir}\n' \
    "$P" "$1" "$1" "$2" > "$P/lib/pkgconfig/$1.pc"
}

deps() {
  run zlib bash -c "cd '$S/zlib' && cmake -S . -B _b $CMAKE -DZLIB_BUILD_TESTING=OFF -DCMAKE_C_FLAGS='$FLAGS' && ninja -C _b install"
  mv -f "$P/lib/libzlibstatic.a" "$P/lib/libz.a"; rm -f "$P/lib/libzlib.dll.a" "$P"/bin/*zlib*.dll
  pc zlib "-lz"
  # LuaJIT builds its code generator with the host compiler, then the library with MinGW
  run luajit bash -c "cd '$S/luajit' && make clean && make -j$(nproc) HOST_CC=gcc CROSS=$T- TARGET_SYS=Windows BUILDMODE=static amalg"
  mkdir -p "$P/include/luajit-2.1"
  cp "$S"/luajit/src/{lua.h,lualib.h,lauxlib.h,luaconf.h,lua.hpp,luajit.h} "$P/include/luajit-2.1/"
  cp "$S/luajit/src/libluajit.a" "$P/lib/libluajit-5.1.a"
  printf 'prefix=%s\nlibdir=${prefix}/lib\nincludedir=${prefix}/include/luajit-2.1\nName: luajit\nDescription: LuaJIT\nVersion: 2.1.0\nLibs: -L${libdir} -lluajit-5.1\nCflags: -I${includedir}\n' \
    "$P" > "$P/lib/pkgconfig/luajit.pc"
  run fribidi bash -c "cd '$S/fribidi' && meson setup --wipe _b $MESON -Ddocs=false -Dbin=false -Dtests=false && ninja -C _b install"
  run freetype bash -c "cd '$S/freetype' && meson setup --wipe _b $MESON -Dzlib=disabled -Dbzip2=disabled -Dpng=disabled \
      -Dharfbuzz=disabled -Dbrotli=disabled && ninja -C _b install"
  run harfbuzz bash -c "cd '$S/harfbuzz' && meson setup --wipe _b $MESON -Dtests=disabled -Ddocs=disabled -Dutilities=disabled \
      -Dglib=disabled -Dgobject=disabled -Dcairo=disabled -Dicu=disabled -Dfreetype=enabled -Dgdi=disabled -Ddirectwrite=disabled \
      -Dintrospection=disabled -Dbenchmark=disabled && ninja -C _b install"
  run libass bash -c "cd '$S/libass' && meson setup --wipe _b $MESON -Dfontconfig=disabled -Ddirectwrite=enabled -Dtest=disabled \
      -Dprofile=disabled -Dfuzz=disabled -Dcheckasm=disabled -Dlibunibreak=disabled && ninja -C _b install"
  run dav1d bash -c "cd '$S/dav1d' && meson setup --wipe _b $MESON -Denable_tools=false -Denable_tests=false && ninja -C _b install"
  run shaderc bash -c "cd '$S/shaderc' && cmake -S . -B _b $CMAKE -DSHADERC_SKIP_TESTS=ON -DSHADERC_SKIP_EXAMPLES=ON \
      -DSHADERC_SKIP_COPYRIGHT_CHECK=ON -DSPIRV_SKIP_EXECUTABLES=ON -DSPIRV_SKIP_TESTS=ON -DENABLE_GLSLANG_BINARIES=OFF \
      -DGLSLANG_TESTS=OFF -DBUILD_SHARED_LIBS=OFF -DCMAKE_C_FLAGS='$FLAGS' -DCMAKE_CXX_FLAGS='$FLAGS' && ninja -C _b install"
  pc shaderc "-lshaderc_combined -l:libstdc++.a"
  run spirv-cross bash -c "cd '$S/spirv-cross' && cmake -S . -B _b $CMAKE -DSPIRV_CROSS_SHARED=OFF -DSPIRV_CROSS_STATIC=ON \
      -DSPIRV_CROSS_CLI=OFF -DSPIRV_CROSS_ENABLE_TESTS=OFF -DSPIRV_CROSS_ENABLE_MSL=OFF -DSPIRV_CROSS_ENABLE_CPP=OFF \
      -DSPIRV_CROSS_ENABLE_REFLECT=OFF -DSPIRV_CROSS_ENABLE_UTIL=OFF -DCMAKE_CXX_FLAGS='$FLAGS' && ninja -C _b install"
  # mpv asks for the shared library's name; this points it at the static ones
  printf 'prefix=%s\nlibdir=${prefix}/lib\nincludedir=${prefix}/include/spirv_cross\nName: spirv-cross-c-shared\nDescription: SPIRV-Cross C API\nVersion: 0.68.0\nLibs: -L${libdir} -lspirv-cross-c -lspirv-cross-hlsl -lspirv-cross-glsl -lspirv-cross-core -l:libstdc++.a\nCflags: -I${includedir}\n' \
    "$P" > "$P/lib/pkgconfig/spirv-cross-c-shared.pc"
  # colour management for gpu-next (ICC profiles); without it libplacebo logs an error every time the video output starts
  run lcms2 bash -c "cd '$S/lcms2' && meson setup --wipe _b $MESON -Dutils=false -Dtests=disabled -Djpeg=disabled -Dtiff=disabled && ninja -C _b install"
  run libplacebo bash -c "cd '$S/libplacebo' && meson setup --wipe _b $MESON -Dvulkan=disabled -Dopengl=enabled -Dd3d11=enabled \
      -Dshaderc=enabled -Dglslang=disabled -Dlcms=enabled -Ddovi=enabled -Dlibdovi=disabled -Ddemos=false -Dtests=false \
      -Dunwind=disabled -Dxxhash=disabled && ninja -C _b install"
}

ffmpeg() {
  run ffmpeg bash -c "cd '$S/ffmpeg' && ./configure --prefix='$P' --target-os=mingw32 --arch=x86_64 --cross-prefix=$T- \
      --cc=$T-gcc-posix --cxx=$T-g++-posix --pkg-config=pkg-config --pkg-config-flags=--static --extra-cflags='$FLAGS' \
      --enable-static --disable-shared --disable-programs --disable-doc --disable-debug --disable-autodetect --enable-w32threads \
      --disable-everything --disable-network --disable-avdevice \
      --enable-d3d11va --enable-dxva2 --enable-libdav1d --enable-zlib \
      --enable-decoder=h264,hevc,av1,libdav1d,mjpeg,png,bmp \
      --enable-hwaccel=h264_d3d11va,h264_d3d11va2,h264_dxva2,hevc_d3d11va,hevc_d3d11va2,hevc_dxva2,av1_d3d11va,av1_d3d11va2,av1_dxva2 \
      --enable-parser=h264,hevc,av1,mjpeg,png,bmp \
      --enable-demuxer=mov,image2,image_jpeg_pipe,image_png_pipe,image_bmp_pipe \
      --enable-protocol=file \
      --enable-filter=buffer,buffersink,abuffer,abuffersink,movie,scale,crop,format,blend,hwdownload,hwupload,setpts,null,anull,aformat,aresample,copy \
      --enable-bsf=av1_frame_split,h264_mp4toannexb,hevc_mp4toannexb && make -j$(nproc) && make install"
}

mpv() {
  run mpv bash -c "cd '$S/mpv' && meson setup --wipe _b $MESON -Dauto_features=disabled -Dcplayer=true -Dlibmpv=false -Dtests=false \
      -Dbuild-date=false -Dlua=luajit -Dwin32-threads=enabled -Dd3d11=enabled -Dshaderc=enabled -Dspirv-cross=enabled -Dd3d-hwaccel=enabled \
      -Dd3d9-hwaccel=enabled -Ddirect3d=disabled -Dgl=enabled -Dgl-win32=enabled -Dgl-dxinterop=enabled -Dgl-dxinterop-d3d9=enabled \
      -Dmanpage-build=disabled -Dhtml-build=disabled -Dpdf-build=disabled && ninja -C _b"
  $T-strip -o "$W/out/mpv.exe" "$S/mpv/_b/mpv.exe"
  # Fail if it needs a DLL that Windows doesn't ship (a MinGW runtime that wasn't linked statically)
  if $T-objdump -p "$W/out/mpv.exe" | grep -iE 'DLL Name: (lib|.*pthread|.*gcc)'; then echo 'mpv.exe needs a MinGW DLL'; exit 1; fi
  echo "out/mpv.exe: $(stat -c %s "$W/out/mpv.exe") bytes"
}

package() {
  local name=mpv-loopscape-${MPV#v} dir
  dir=$(mktemp -d)
  cp "$W/out/mpv.exe" "$dir/"
  {
    echo "mpv.exe for Loopscape, built by build/mpv/build-mpv.sh from https://github.com/choco-mazapan/loopscape"
    echo "Source code: $name-source.tar.xz, next to this archive on the same release."
    echo
    for d in mpv ffmpeg libplacebo dav1d libass freetype fribidi harfbuzz zlib lcms2 luajit shaderc \
             shaderc/third_party/glslang shaderc/third_party/spirv-tools shaderc/third_party/spirv-headers spirv-cross; do
      printf '%-36s %s %s\n' "$d" "$(git -C "$S/$d" describe --tags --always 2>/dev/null)" "$(git -C "$S/$d" rev-parse HEAD)"
    done
    echo
    echo "Compiler: $($T-gcc-posix --version | head -1)"
  } > "$dir/VERSIONS.txt"
  rm -f "$W/out/$name.7z"
  7z a -mx=9 "$W/out/$name.7z" "$dir/mpv.exe" "$dir/VERSIONS.txt" > /dev/null
  cp "$(realpath "$0")" "$S/build-mpv.sh"
  tar -C "$S" --exclude=.git --exclude=_b --sort=name --owner=0 --group=0 --numeric-owner \
      --transform "s,^,$name-source/," -cf - . | xz -T0 -6 > "$W/out/$name-source.tar.xz"
  rm -r "$dir" "$S/build-mpv.sh"
  ls -l "$W/out/$name.7z" "$W/out/$name-source.tar.xz"
}

for step in $STEPS; do "$step"; done
