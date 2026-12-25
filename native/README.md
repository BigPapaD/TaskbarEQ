# projectM

`win-x64/libprojectM-4.dll` plays the fullscreen visualizer's MilkDrop presets. It is an unmodified build of
[projectM](https://github.com/projectM-visualizer/projectm), version 4.2.0 in development, and comes under the
GNU LGPL 2.1, whose text is in [THIRD-PARTY-NOTICES.txt](../THIRD-PARTY-NOTICES.txt).

* Source: https://github.com/projectM-visualizer/projectm, commit `666e06826a44817cf593e86b6a18e9b66394a566`
* SHA-256 of the DLL: `14e1b5d30ba35b0d9406c08cc8dfd6d4ab88e0caf8961c1020f4d37ab40133d0`

TaskbarEQ needs this version or newer: 4.1 can't draw into a picture of ours (`projectm_opengl_render_frame_fbo`).

## Using another build

Put your own `libprojectM-4.dll` (64-bit) next to `TaskbarEQ.exe`. It is used instead of the one inside the exe. To build
TaskbarEQ with it, replace the file in `win-x64`.

## Building it

On Ubuntu, with `cmake`, `ninja-build` and `g++-mingw-w64-x86-64-posix`:

```
git clone https://github.com/projectM-visualizer/projectm
cd projectm
git checkout 666e06826a44817cf593e86b6a18e9b66394a566
git submodule update --init
cmake -S . -B build -G Ninja -DCMAKE_SYSTEM_NAME=Windows -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_C_COMPILER=x86_64-w64-mingw32-gcc-posix -DCMAKE_CXX_COMPILER=x86_64-w64-mingw32-g++-posix \
  -DCMAKE_RC_COMPILER=x86_64-w64-mingw32-windres -DCMAKE_C_FLAGS=-DSTBI_WINDOWS_UTF8 \
  -DBUILD_SHARED_LIBS=ON -DENABLE_PLAYLIST=OFF -DENABLE_SYSTEM_PROJECTM_EVAL=OFF -DCMAKE_SHARED_LINKER_FLAGS="-static -s"
cmake --build build
```

The result is `build/src/libprojectM/libprojectM-4.dll`. `STBI_WINDOWS_UTF8` lets it open textures in folders whose names
have accents or other special letters.
