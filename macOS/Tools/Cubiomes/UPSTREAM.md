# cubiomes for Apple Silicon

The Mac build uses Cubitect’s [cubiomes](https://github.com/Cubitect/cubiomes) under the MIT license. The upstream copyright notice and license are in `Vendor/LICENSE` in the sources and `licenses/texts/cubiomes-MIT.txt` in the app’s Legal folder.

| Input | Upstream source | SHA-256 |
| --- | --- | --- |
| Generator, structures, noise, colors, headers and tables | [53b86c8bee85806347d3051b2f43d7ca206f7aba](https://codeload.github.com/Cubitect/cubiomes/zip/53b86c8bee85806347d3051b2f43d7ca206f7aba) | `3ae650d62afe053ba01660865672c9a7c686ac657b94d8879b71f578dcaef5fa` |
| Additional biome table for 1.21.5 | [ca9fcb4e2b4f29a88b15a19fe1f00a73bf503ec2](https://raw.githubusercontent.com/Cubitect/cubiomes/ca9fcb4e2b4f29a88b15a19fe1f00a73bf503ec2/tables/btree215.h) | `aed417d0243003ed4ff470de77fa3cbdd3288f2d935b268800dee4593b24af96` |

Both downloads were checked against the source pins used by PCL Living Fork. The build runs offline. It checks each unmodified source file against `SHA256SUMS`, then applies the 1.21.5 dispatch change to temporary copies. The 26.2 parameter tree is experimental.

The launcher supplies its own eight-function C bridge and builds an arm64 dynamic library with Apple Clang, wrapping integer arithmetic and disabled floating-point contraction. Only those bridge functions are exported. The workbench loads the signed component from the core application directory. The adapter predicts biome locations, approximate surface heights, slime chunks, spawn and candidate structures. Results may differ from saved worlds and modified world generators.
