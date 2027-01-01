# Python for WebAssembly

`python-3.14.bin` holds CPython 3.14.11 and its own library, made with `tools/PythonPack` out of
https://github.com/brettcannon/cpython-wasi-build (release v3.14.11, python-3.14.11-wasi_sdk-24.zip, build scripts under the MIT licence).

Changed: what is only for debugging is gone, its memory has a limit of 384 MB, and the library is compiled, without the parts that can't work here (network, windows, threads, tests).

Python is under the licence of the Python Software Foundation, see LICENSE.txt. How BrainSpawn runs it: Plans/code-sandbox.md.
