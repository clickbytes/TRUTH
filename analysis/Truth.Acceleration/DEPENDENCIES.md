# Dependency and license note

- `ILGPU` 1.5.3 and `ILGPU.Algorithms` 1.5.3 are pinned only in this isolated experiment. They are not dependencies of `Truth.Core` or the CLI.
- The ILGPU project states that it uses the University of Illinois/NCSA Open Source License. Its license requires preserving notices/disclaimers in source distributions, reproducing them for binary distributions, and restricts endorsement using project/contributor names. This experiment distributes no ILGPU binaries or modified ILGPU source.
- `packages.lock.json` records resolved NuGet versions. The harness requires an installed CUDA-capable NVIDIA driver/device for `--benchmark`; it exits with an unavailable message when CUDA cannot be enumerated. The recorded machine has an NVIDIA GeForce RTX 3070 Ti and Intel UHD 770.

Sources: [ILGPU 1.5.3 NuGet package](https://www.nuget.org/packages/ILGPU/1.5.3), [ILGPU license text](https://github.com/m4rs-mt/ILGPU/blob/master/LICENSE.txt), [ILGPU accelerator setup](https://ilgpu.net/docs/02-beginner/01-context-and-accelerators/), [ILGPU math support](https://ilgpu.net/docs/03-advanced/04-math-functions/).
