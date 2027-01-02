## 2027-01-02 — Local 3D character editor

- The [Three.js 0.180.0](https://www.npmjs.com/package/three/v/0.180.0) viewport includes the [MIT notice](Исходники/AIHub/Licenses/texts/character3d-three-MIT.txt). The build uses esbuild 0.25.12.
- Character templates use [MPFB 2.0.18 graphical data](https://github.com/makehumancommunity/mpfb2/blob/v2.0.18/LICENSE.md) and [MakeHuman System Assets CC0](https://static.makehumancommunity.org/assets/assetpacks/makehuman_system_assets.html). See the [CC0 dedication](Исходники/AIHub/Licenses/texts/character3d-mpfb-CC0.md). MPFB code is a development tool. User-supplied assets retain their own terms.
- [Blender 4.5.18 LTS](https://download.blender.org/release/Blender4.5/blender-4.5.18-windows-x64.zip) runs in a separate process. The portable Windows archive retains its original [GPL-3.0-or-later and third-party notices](Исходники/AIHub/Licenses/texts/character3d-blender-4.5.18.md). The [render script](Исходники/AIHub/Services/Character3D/Blender/render.py) ships as source under GPL-3.0-or-later. See [Blender sources](https://download.blender.org/source/blender-4.5.18.tar.xz) and the [distribution checklist](Runtime/Character3D/README.md).

## 2026-12-20 — WaveCut screenwriter downloads

The optional [WaveCut Qwen4 weights](https://huggingface.co/WaveCut/Qwen4-35B-A3B-UD-IQ4_XS-NInfer-all/tree/8b9b81171545662df45815b77aed3d28c6fd16ab) and [PLE table](https://huggingface.co/WaveCut/Qwen4-35B-A3B-ngram-table-NInfer-all/tree/f11ba7adcab2d13907ca6d264c7428484bf76ff3) use the Apache 2.0 license. LOPATA-AI-Hub maintains byte-identical copies for recovery. See the [sources](Исходники/AIHub/Licenses/texts/WaveCut-sources.txt), [model notice](Исходники/AIHub/Licenses/texts/WaveCut-model-NOTICE.txt) and [PLE notice](Исходники/AIHub/Licenses/texts/WaveCut-ple-NOTICE.txt).

[NInfer-all for Windows](https://github.com/iamwavecut/ninfer-all/releases/tag/2026-12-19.9) is downloaded from the original release. Its Apache 2.0 code, NVIDIA CUDA libraries, FFmpeg and other dependencies retain their respective licenses in the upstream package.

## 2026-12-19 — ACE Music V1 Flash and the Flash / YuE2 FTW hybrid

LOPATA offers [ACE Music](https://acemusic.ai) V1 Flash BF16 as an optional download. [GGUF files](https://huggingface.co/Serveurperso/ACE-Music-V1-Flash-GGUF/tree/ecafd84bdfeb3335ef97736c56b1cd21bada8000) by Serveurperso are covered by the [community license](Исходники/AIHub/Licenses/texts/ACE-Flash-LICENSE.txt) and [notice](Исходники/AIHub/Licenses/texts/ACE-Flash-NOTICE.txt). The hybrid reuses the installed Flash and YuE2 FTW components.

The Windows runtime includes [acemusic.cpp](https://github.com/ServeurpersoCom/acemusic.cpp/tree/83c10ad23774d71cc6796581c319b613bd7d42c3) with the [LOPATA build scripts and patches](Инструменты/MusicFlash/prepare.ps1). See the [component list and associated license texts](Исходники/AIHub/Licenses/music-flash-entries.json) for the runtime, GGML, CUDA, Microsoft Visual C++ runtime, OpenMP and other dependencies.

## 2026-12-13 — Chinese song lyrics in Song to Clip

LOPATA downloads [Qwen3-ASR-1.7B-hf](https://huggingface.co/Qwen/Qwen3-ASR-1.7B-hf/blob/bcd2b5b7f32b480ab5790554cfa8347f246a14f3/README.md) for transcription and [Qwen3-ForcedAligner-0.6B-hf](https://huggingface.co/Qwen/Qwen3-ForcedAligner-0.6B-hf/blob/c07281df297b9905d24a508279258cccf987a064/README.md) for alignment on demand from the Qwen Team’s repositories. Both pinned model cards declare [Apache-2.0](Исходники/AIHub/Licenses/texts/Apache-2.0.txt). Neither revision lists a separate NOTICE file. Rights to recordings and lyrics remain separate.

The local worker uses the original [Hugging Face Transformers 5.15.1 wheel](https://pypi.org/project/transformers/5.15.1/) from PyPI. The [license from the wheel](Исходники/AIHub/Licenses/texts/transformers-LICENSE.txt) is Apache-2.0. The optional model files and wheel are downloaded separately from the application. Existing Python and PyTorch notices still apply.

## 2026-12-10 — Living Arcade / GameDojo-4B

Living Arcade uses LOPATA's existing local llama.cpp runtime for tactical decisions. LOPATA downloads the pinned GGUF and vision projector directly from Hugging Face at the user's request and verifies their sizes and SHA-256 digests. The upstream model card leaves the weight license unspecified. The separate benchmark code has a non-commercial research license and is not included. Installers, engine sets and file updates do not contain the model weights or projector.
[Benchmark license](https://raw.githubusercontent.com/THUSI-Lab/GameDojo/main/LICENSE) · [Model card](https://huggingface.co/THUSI-Lab/GameDojo-4B) · [Quantized files](https://huggingface.co/mradermacher/GameDojo-4B-GGUF) · [Packaged notice](Исходники/AIHub/Licenses/texts/living-arcade-gamedojo-weights-NOTICE.txt)

## 2026-12-07 — Optional CPU temperature sensor

LibreHardwareMonitorLib 0.9.6 is used by the Windows CPU sensor service.
[MPL 2.0](Исходники/AIHub/Licenses/texts/LibreHardwareMonitor-MPL-2.0.txt) · [Upstream source](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/v0.9.6) · [Third-party notices](Исходники/AIHub/Licenses/texts/LibreHardwareMonitor-THIRD-PARTY-NOTICES.txt)

The original signed PawnIO Setup 2.2.0 is redistributed unchanged for optional installation. [Terms](Исходники/AIHub/Licenses/texts/PawnIO-Installer-Terms.txt) · [Official release](https://github.com/namazso/PawnIO.Setup/releases/tag/2.2.0)

## 2026-12-07 — LOPATA resource monitor

Microsoft TraceEvent 3.2.6 and Microsoft Diagnostics Client 0.2.510501 are
distributed under the MIT license. [MIT license](Исходники/AIHub/Licenses/texts/TraceEvent-MIT.txt)
· [TraceEvent](https://github.com/microsoft/perfview) · [Diagnostics Client](https://github.com/dotnet/diagnostics)

## 2026-12-02 — Standalone Lopatomet game export

EXE export uses the single-file app host and bundler from Microsoft's .NET SDK.
The exported runtime includes Microsoft.NETCore.App and Microsoft.WindowsDesktop.App.
[.NET SDK license](https://github.com/dotnet/sdk/blob/main/LICENSE.txt) · [.NET runtime license](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT) · [WPF license](https://github.com/dotnet/wpf/blob/main/LICENSE.TXT)

## 2026-12-01 — Throwing Games target sound

The procedural synthesizer uses a C# adaptation of the MT19937 recurrence,
single-word initialization, and 53-bit output used by the reference renderer.
[MT19937 notice and license](Исходники/AIHub/Licenses/texts/ThrowingGame-MT19937-LICENSE.txt).

## 2026-11-30 — Throwing Games terrain analysis

Terrain analysis uses MoGe-2 ViT-S Normal weights (MIT), pinned MoGe code
(MIT with Apache-2.0 DINOv2), and utils3d (MIT). SegFormer B0 ADE20K weights
are subject to NVIDIA's terms for research and evaluation. The app acquires
these components from the upstream repositories after consent.
[Component licenses](Исходники/AIHub/Licenses/catalog.json) · [NVIDIA terms](https://github.com/NVlabs/SegFormer/blob/master/LICENSE)

## 2026-11-26 — Video converter and video upscale runtime

The bundled LGPL 2.1+ FFmpeg revision `8.1.3-video-upscale-5` includes software
AV1 encoding and decoding with libaom 3.12.1. It also includes SVT-AV1 3.0.2,
its pinned BSD-2-Clause cpuinfo dependency and Kvazaar 2.3.2 (BSD-3-Clause).
The libaom and SVT-AV1 notices include the Alliance for Open Media Patent
License 1.0. NVIDIA NVENC uses the existing pinned Video Codec SDK headers
and already installed drivers. Licenses, source URLs, archive hashes and build
recipes accompany the FFmpeg payload. [Source manifest](Инструменты/VideoUpscaleRuntime/codec-sources.json)

## 2026-11-25 — Song to Clip / Deno RTX

The optional generation speed-up uses the official PyTorch 2.10.0 CUDA 13 wheel (BSD-3-Clause with bundled third-party notices) and the CUDA 13 build of SageAttention 2.2.0 (Apache-2.0). The local runtime uses Comfy Kitchen for sparse sampling. [Component licenses](Исходники/AIHub/Licenses/catalog.json) · [Runtime file inventory](Исходники/AIHub/Tools/song-clip-deno-sol-trees.json.gz)

The progressive H3 workflow uses the existing Any Song montage and LBH-123-AI latent upscaler. Deno2026's H3 workflows inspired the experiment. Optional local finishing uses the NVIDIA Video Effects SDK 0.2.0.0 under NVIDIA's terms, retained in the downloaded wheel. Compatible CUDA profiles use the Apache-2.0 SageAttention wheel built by Comfy-Org and the MIT-licensed Triton Windows dependency. [NVIDIA package](https://pypi.nvidia.com/nvidia-vfx/) · [Component licenses](Исходники/AIHub/Licenses/catalog.json)

## 2026-11-25 — Song to Clip / pi-H3 DWD

The optional pi-H3 DWD runtime uses Lakonik's INT8 ConvRot two-step and four-step adapters under the MiniMax H3 Community License. It also downloads ComfyUI 0.46.0 under GPL-3.0, the pinned ComfyUI-piFlow extension under Apache-2.0 and Comfy Kitchen 0.2.41 under Apache-2.0. The component license catalog records the release sources, notices and exact revisions. The option uses the existing Geekatplay FL2VA diffusion, text encoder, video VAE and SDXL storyboard weights. [Component licenses](Исходники/AIHub/Licenses/catalog.json) · [Runtime inventory](Исходники/AIHub/Tools/song-clip-pi-h3-components.json.gz)

## 2026-11-22 — LOPATA PC Inspector

The local report component includes IBM Granite TSPulse R1 at revision `2e64fcdc2a06d3565dfadaf0065c0ab5055f80f2` and the official `granite-tsfm` 0.3.12 pipeline, both under Apache-2.0. It uses the managed CPython and PyTorch CPU environment with its existing acquisition and licence flow. The locked overlay retains upstream license files in the installed wheel metadata. [IBM model](https://huggingface.co/ibm-granite/granite-timeseries-tspulse-r1/tree/2e64fcdc2a06d3565dfadaf0065c0ab5055f80f2) · [IBM pipeline](https://github.com/ibm-granite/granite-tsfm/tree/v0.3.12) · [Overlay lock](Инструменты/Inspector/tspulse-wheels-win-x64.txt)

## 2026-11-22 — Image layer text recognition

The optional OCR bundle contains the PaddleOCR PP-OCRv6 Small detector and recognizer and the PP-OCRv5 Cyrillic recognizer. The ONNX conversions by RapidOCR contributors are distributed under Apache-2.0. The original license is available in the component license catalog. The pinned files are recorded in the managed model catalog. [PaddleOCR project](https://github.com/PaddlePaddle/PaddleOCR) · [RapidOCR model license notice](https://github.com/RapidAI/RapidOCR/blob/main/python/MODEL_LICENSES.md)

## MiniMax H3-Image

Powered by MiniMax-H3-Image. The model files and compatible stable-diffusion.cpp archives are downloaded separately. The gallery examples are AI-generated. MiniMax-H3-Image is licensed under the MiniMax-H3-Image Community License Agreement, Copyright © 2026 MiniMax. All Rights Reserved.

## NabyScape — LOPATA Edition

The island is based on [NabyScape by BillyNabil](https://github.com/BillyNabil/nabyscape) under the MIT License. The corresponding fork is [NabyScape — LOPATA Edition](https://github.com/PiTrolKun/NabyScape-LOPATA-Edition). The island package contains the original copyright and license in `NabyScape/LICENSE` and the notices for bundled dependencies in `NabyScape/licenses`.

## 2026-11-11 — Qwen-Image-2.1

Qwen-Image-2.1 Base GGUF Q4_K (leejet), Turbo INT8 (Comfy-Org) and the shared Qwen Image 2.1 VAE are optional downloads under the Qwen Research License. Their Qwen3-VL-8B text encoders are available separately under Apache-2.0. The research license and Apache-2.0 notices are included in the component license catalog. Source repositories, exact revisions and hashes are pinned in [the image generation manifest](Исходники/AIHub/Tools/image-generation-manifest.json). [Qwen license](https://huggingface.co/Qwen/Qwen-Image-2.1-Turbo/blob/fc13ba1986fcb905854dc8de2f52eee395f49b5b/LICENSE).

## 2026-11-11 — 1C assistance, 0.7.74-dev

AvalonEdit 6.3.1.120 is bundled under MIT. Source revision: https://github.com/icsharpcode/AvalonEdit/tree/862415d51eddc9eac93f462dbc522ffbf929cd52 . Original license: Licenses/texts/OneC-AvalonEdit-MIT.txt. Copyright: AlphaSierraPapa / AvalonEdit contributors.

BSL Language Server 1.0.7 is an optional download, executed as a separate process. Complete analyzer source and original LGPL-3.0 license: https://github.com/1c-syntax/bsl-language-server/tree/v1.0.7 . The official Windows archive includes OpenJDK 25.0.4 under GPL-2.0 with Classpath Exception and additional notices. The original runtime/legal directory and JAR dependency notices remain intact. Original LGPL, GPL3 and Java license texts are included in the component license catalog. The application does not modify or relink the checker/JRE or install Java in Windows.

Pinned archive: bsl-language-server_win.zip, 168253085 bytes, SHA-256 fed523e3b6d1d64c65a0df08ff74088c4d26eb3c550a2ff776c84ac2c8655c30. Tools/OneC/bsl-runtime-files.json pins all 319 extracted files. No proprietary 1C platform, database, commercial configuration or OneScript execution runtime is redistributed. Optional acknowledgements do not change historical base terms.

## 2026-11-09 — Unicode character library and typing suggestions

LOPATA bundles a generated character and emoji catalogue from Unicode 18.0.0
UnicodeData, Blocks, DerivedName and emoji-test, and Russian/English emoji annotations
and Russian/English currency names from Unicode CLDR release-49.
These data are distributed under Unicode License V3, SPDX Unicode-3.0.
The complete original notice and license are retained in
`Исходники/AIHub/Licenses/texts/Unicode-18.0-CLDR49.txt` and shipped with the application.
Sources: https://www.unicode.org/Public/18.0.0/ucd/ReadMe.txt,
https://www.unicode.org/Public/18.0.0/emoji/emoji-test.txt,
https://github.com/unicode-org/cldr/tree/release-49/common,
https://www.unicode.org/license.txt.
The modified catalogue excludes control commands, unassigned positions,
surrogates and private-use characters, and combines standard emoji sequences
with translated names and search keywords. No font files are redistributed.
Source hashes, generated-file hash and versions are pinned in
`Tools/OfficeUnicode/manifest.json`; the reproducible developer script is
`Инструменты/OfficeSymbols/build_unicode.py`.

## 2026-11-04 — optional Gemma chat vision projector

Let it out can download `mmproj-F16.gguf` (1,193,058,784 bytes) from
https://huggingface.co/unsloth/gemma-4-26B-A4B-it-qat-GGUF/tree/7b92b5b28818151e8669af2e45e88d6086f490dd
Google upstream / Unsloth GGUF declares Apache-2.0. The standard license is
retained in `Licenses/texts/Apache-2.0.txt` and the optional module is registered
in the shared license catalogue. Keep the license and applicable notices when
redistributing. The module is downloaded separately, not bundled with the installer.
No new document/image parser dependencies were added.
## 2026-10-22 — static SVG rendering

LOPATA bundles the official Windows x64 resvg 0.47.0 CLI (MIT OR Apache-2.0).
Source: https://github.com/linebender/resvg/releases/tag/v0.47.0
Original LICENSE-MIT, LICENSE-APACHE and dependency notices from the official
vendored source distribution are retained under VectorRuntime and
Licenses/texts/svg-resvg-*. The pinned binary is unmodified. The source archive
SHA256 is 22d12bf638479688f3762ac951446f51ca75cb24c6853b23384f96fda02096c5.
Reproduction and file inventory: prepare-vector-renderer.ps1 and
Tools/vector-renderer-files.json. The developer's Node/Sharp runtime is not a
product dependency. Existing Qwen3.8-27B-Ridge model terms still apply separately.

## 2026-10-22 — local CPU dictation

LOPATA integrates NVIDIA Parakeet TDT 0.6B v3 in the csukuangfj INT8 conversion
(CC BY 4.0; conversion is a format/precision modification). Model weights are
an optional separate download pinned to revision 2bda32ec70b097a55adaa07d9a7173915b43cc78.
NVIDIA model: https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3
Conversion: https://huggingface.co/csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8
The official sherpa-onnx 1.13.8 Windows CPU NuGet runtime and net10.0 binding
are bundled (Apache-2.0). The included ONNX Runtime DLL is 1.28.2, MIT with
its original third-party notices. NAudio.WinMM 2.3.0 is MIT licensed.
Original texts and attribution are retained in Licenses/texts/dictation-*.
Runtime preparation and SHA256 inventory are in prepare-dictation-runtime.ps1
and Tools/dictation-runtime-files.json. The LOPATA adapter uses UTF-8 config
strings instead of upstream Windows LPStr; inference stays in the official runtime.

## 2026-10-22 — ACE XL retake compatibility

The pinned XL checkpoint d4a0b288 includes older remote model code that accepts
but ignores retake kwargs. Tools/music_ace_retake.py wraps its existing noise
factory using the exact variance-preserving sin/cos formula from the MIT-licensed
ACE-Step source ca1e85fe9430179831e6bc6be790c332190a3866,
acestep/models/xl_turbo/modeling_acestep_v15_xl_turbo.py.
The existing ACE MIT license and source snapshot remain bundled. No model weights,
checkpoint files or original source archive are rewritten. The compatibility path
checks the loaded model-code SHA256 and records actual noise transformation.

## 2026-10-22 — Studio ABC CPU helper

The optional Studio score UI uses the pinned YuE2-Studio score parser/writer,
sections and lyric scheduler at c3e214f3a65f3f56c18e107127ebd2ebad5150ad.
Original MIT license is preserved in Инструменты/MusicScore/LICENSE-Studio.txt.
The upstream modules credit pytraveler/YuE2-ComfyUI (Apache-2.0); the deployed
MusicScoreRuntime package includes that license, the LOPATA GPL-3.0 license,
Source.zip, Cargo.lock, dependencies.json and original notices for all 25 crates.
Own JSON adapter and local two-voice preview do not copy a synthesizer or sound bank.
Package score-c3e214f3-3 is immutable and checked by SHA256 before execution.
This does not change existing Studio engine/model license conditions.

## 2026-10-21 — MIDI import/export

DryWetMIDI 8.0.3 by Maxim Dobroselsky, MIT (Copyright (c) 2018 Maxim Dobroselsky).
Source: https://github.com/melanchall/drywetmidi/tree/v8.0.3
Original license is included at Исходники/AIHub/Licenses/texts/music.midi_DryWetMIDI-LICENSE.txt.
Used for SMF import/export and timing conversion. No third-party editor, SoundFont,
voice bank, ComfyUI node code or transcription model is copied by this feature.

## 2026-10-21 — optional music score transcription

SheetSage2 and MERT-v2-FullSong (M-A-P), CC BY-NC 4.0 and published model-card
conditions; optional GGUF downloads by Serveurperso, pinned revision
 e630f2b8f6aedf8254c3186438633c1b5eeaf80a. Complete downloaded model cards and
available original license texts with source revisions are retained under
`Исходники/AIHub/Licenses/texts/music.cover-score_*`. Existing native engine
licenses remain in force. No ComfyUI node-pack code was copied into the product.
The ACE adapter calls the pinned official API. Existing whisper.cpp and Whisper
MIT components are reused for optional lyric transcription.

## 2026-10-21 — optional song separation

HT-Demucs 6s ONNX export: StemSplitio revision
49df9b6989cf2150840ea65b0bef77a2e471b678, declared MIT; original Meta Demucs
MIT license is retained. ONNX Runtime 1.23.2 CPU/CUDA and isolated dependency
wheels are optional managed downloads, not installations into ACE or system Python.
Original model card, Demucs license and complete wheel notices are retained in
`Исходники/AIHub/Licenses/texts/music.stems_*`. NumPy BSD and other wheel conditions
remain applicable. CUDA/cuDNN come from the separately licensed hardware profile.
See `Инструменты/MusicStems/README.md` and the embedded per-file SHA256 manifest.
No rights to input recordings are supplied by this mechanism.

## 2026-10-17 — metadata utility

The optional bundled metadata.exiftool runtime is the official ExifTool 13.59 Windows x64 package.
The original Perl/ExifTool sources, GPL-3.0 LICENSE, CC0 launcher notice and complete
Strawberry Perl license archive are retained in MetadataRuntime. Catalog notices and
the archive are also included in Licenses/texts. See [the pinned recipe](Инструменты/MetadataRuntime/README.md).
No system installation, GPU or model is required. Existing audio/video helpers keep their own terms.

## 2026-10-07 — music audio runtime

The separate `music.audio` bundle uses FFmpeg 8.1 LGPL shared libraries,
Opus 1.5.2 (BSD-3-Clause and IPR notice), and LAME 3.100 (LGPL-2.0-or-later).
No GPL/nonfree codecs or network protocols are enabled. Replaceable DLLs,
original licenses, MinGW/GCC runtime notices and exact corresponding sources
accompany every bundle in `MusicAudioRuntime`. See
[the reproducible recipe](Инструменты/MusicAudioRuntime/README.md) and
[component notice](Исходники/AIHub/Licenses/texts/music-audio-NOTICE.md).
The source ZIP includes the FFmetadata escaping fix, configuration and toolchain
inventory. Reverse engineering to debug modifications to LGPL components is
permitted. This runtime does not replace the separate video capture bundle.

## 2026-10-07 — managed hardware libraries

Active GGUF and image-generation scenarios use separate CPU/Vulkan bundles:
llama.cpp b9442 (`d4c8e2c29ce2fb9a251a0a4a16d6c857b4f70f8c`, MIT),
stable-diffusion.cpp `3f8527a46c54ecf4cb4ed6003da8e8982283c73c` (MIT and preserved
third-party notices), Microsoft VC/Redist 14.44.35211.0 and Vulkan Loader 1.4.304.0.
Build/package recipes, original notices and archive/file SHA-256 manifests are
retained. The old mandatory llama CUDA/libomp payload is retired; historical
entries below do not describe its current delivery.

Managed Python 3.12.10 profiles use pinned upstream downloads: PyTorch 2.10
CPU/CUDA 12.6/CUDA 12.8/XPU, or AMD PyTorch 2.9.1 / Windows ROCm 7.2.1;
Transformers 5.3.0. Original package licenses and notices are retained in each
profile and `Исходники/AIHub/Licenses/texts/python-*-NOTICES.txt`.
Separate catalog entries cover Microsoft redistributables, Intel OpenMP/XPU,
NVIDIA CUDA/cuDNN and the AMD component terms. Acquiring a CPU profile does not
require CUDA agreement. Profiles are assembled from original sources, not
redistributed as a repackaged Python binary archive. NCNN Real-CUGAN's original
Microsoft vcomp140.dll is covered by its separate redistributable entry.

Additional Jelly dependencies retain their existing separate notices and
version reports; this does not claim a complete transitive license audit.
See [hardware matrix](Документы_проекта/АППАРАТНАЯ_ПОДДЕРЖКА.md) and the component
license catalog for sources, versions, delivery and physical test boundaries.

## 0.4.1-beta — CUDA и Vulkan для YuE2

Музыкальный GPU-комплект содержит CUDA SM86/SM89/SM120a, Vulkan и CPU через
GGML_BACKEND_DL. Отдельный CPU AVX2 комплект сохраняется. Pins yue2.cpp/GGML
и условия CUDA/MSVC прежние; оригинальные MIT уведомления не менялись.
Vulkan-Headers v1.4.363: MIT или Apache-2.0; Vulkan-Hpp v1.4.363: Apache-2.0.
Полные оригинальные тексты находятся в `MusicRuntime/win-cuda128-x64/LICENSE-Vulkan.txt`
и `Licenses/texts/music-Vulkan-LICENSE.txt`, каталог ID `runtime.music-yue2-vulkan`.
Источники: https://github.com/KhronosGroup/Vulkan-Headers/tree/v1.4.363/LICENSES
и https://github.com/KhronosGroup/Vulkan-Hpp/blob/v1.4.363/LICENSE.txt.
LunarG SDK используется только для сборки, не поставляется и не устанавливается.
Системные NVIDIA/Vulkan драйверы в комплект не входят и не изменяются.
Наш probe и рецепт сборки доступны в `Инструменты/MusicNative` и
`Инструменты/build-music-native.ps1` под GPL-3.0-or-later.

## 0.4.0-beta — поставка музыкального runtime

YuE2 (pin 11c1ecb084329200e22fcb286e252b847442ea5c), GGML
(40e16e4a814f7fe851a0c486fb9e8c722e957830) и yyjson: оригинальные MIT LICENSE
сохранены рядом с бинарниками. CPU AVX2 и CUDA 12.8 SM89 размещаются
в MusicRuntime/win-x64 и MusicRuntime/win-cuda128-x64 каталога приложения;
это же содержимое включено в подписанное файловое обновление.
CUDA: только cudart 12.8.90 и cuBLAS 12.8.4.1 из проверенных официальных архивов,
полный NVIDIA LICENSE; nvcc/CCCL/SDK не распространяются.
Microsoft CRT 14.44.35112: неизменённые msvcp140.dll, vcruntime140.dll,
vcruntime140_1.dll из Visual Studio 2022 VC/Redist/MSVC/x64/Microsoft.VC143.CRT;
app-local поставка, без системной установки. Полный текст условий в
Licenses/texts/music-MSVC-RUNTIME.txt. Источники:
https://learn.microsoft.com/en-us/visualstudio/releases/2022/redistribution и
https://visualstudio.microsoft.com/license-terms/vs2022-cruntime/.
Все компоненты учтены в штатном каталоге лицензий. Веса скачиваются отдельно.
Проектная GPL не заменяет условия отдельных библиотек или моделей.
Записи о локальной подготовке ниже сохранены как история.

## YuE2 native runtime — 2026-10-05

Local development runtime: yue2.cpp revision
11c1ecb084329200e22fcb286e252b847442ea5c (ServeurpersoCom/yue2.cpp),
GGML revision 40e16e4a814f7fe851a0c486fb9e8c722e957830 and yyjson, under MIT.
Original copyright and permission texts are preserved in the native packs
and Исходники/AIHub/Licenses/texts/music-*.txt; catalog ID runtime.music-yue2.
The CUDA 12.8 SM89 pack additionally uses NVIDIA cudart 12.8.90 and
cuBLAS 12.8.4.1. Catalog ID runtime.music-yue2-cuda128; complete NVIDIA archive
license and third-party notices: Исходники/AIHub/Licenses/texts/music-CUDA-EULA.txt.
Official archive manifest: https://developer.download.nvidia.com/compute/cuda/redist/redistrib_12.8.1.json.
Build-only nvcc 12.8.93/CCCL 12.8.90 are kept outside the application.
These are local developer packs, tested on RTX 4090; no installer/update
containing these packs has been published. Model license entries are unchanged.

## Music genre vocabulary — 2026-10-05

Content/MusicGenres.json contains 2208 genre names and MBIDs extracted from
https://musicbrainz.org/genres on 2026-10-05. MusicBrainz identifies genre names
and MBIDs as CC0 core data: https://musicbrainz.org/doc/MusicBrainz_Database.
No user tags, artist/recording genre associations or other supplementary data
are included. Snapshot SHA-256:
A9B4518FC449F876CF4F4142EB10199227DFBD5509C5EF8AB2CA0148BE994308.
Catalog ID: builtin.music-genres. Full CC0 legal text:
Исходники/AIHub/Licenses/texts/music-genres-CC0.txt (official Creative Commons text).
Russian search hints and instrument recommendations are original project data.

# THIRD PARTY NOTICES — AI_HUB

## Music editor tokenizer — 2026-10-05

The C# NFC/pre-tokenization/byte-BPE implementation follows the YuE2 tokenizer
protocol in yue2.cpp, commit `11c1ecb084329200e22fcb286e252b847442ea5c` (MIT).
Original copyright and permission text: `Исходники/AIHub/Licenses/texts/music-tokenizer-MIT.txt`.
Catalog ID: `builtin.music-tokenizer`. This component does not include a native
inference engine or any model weights. Token tables are read from the separately
installed GGUF, subject to its existing model license entry.

## Image processing utility — 2026-10-04

ImageMagick 7.1.2-30 is also bundled for the image utility. Its existing
`native.imagemagick` catalog entry and original LICENSE/NOTICE cover this use.
The executable, configuration and color profiles are packaged together.

Optional AI components are downloaded from upstream only after user action:

- Real-ESRGAN ncnn Vulkan 20220424: BSD-3-Clause model project, MIT implementation.
- Real-CUGAN ncnn Vulkan 20220728: MIT model project and implementation.
- SwinIR v0.0 DF2K classical SR: Apache-2.0; Swin-Transformer and KAIR MIT notices.
  Network source at commit 6545850fbf8df298df73d81f3e8cba638787c8bd is bundled;
  modified inference helper imports are marked in that file. Weights are optional.
- Pillow 11.3.0: HPND, private optional wheel with its bundled notices.
- Native bundles include ncnn BSD-3-Clause, libwebp, stb and dirent notices.

Pinned URLs, sizes and SHA-256: `Исходники/AIHub/Tools/image-utility-ai-manifest.json`.
Full original texts: `Исходники/AIHub/Licenses/texts/image-utility-*`.
Catalog entries describe the distribution method and licensing evidence, including
the absence of a separate upstream license declaration for every weight file.
Microsoft runtime DLLs remain in the original optional upstream archives; these
AI archives and model weights are not redistributed inside the application.

## Optional image generation — 2026-10-03

The application can download a separate stable-diffusion.cpp/CUDA runtime and
model weights at the user's request. No image-model weights are bundled here.
Pinned artifact revisions, sizes, SHA-256 and upstream URLs are recorded in
`Исходники/AIHub/Tools/image-generation-manifest.json`. Component terms are registered
in `Исходники/AIHub/Licenses/image-generation-entries.json` and the shared catalog.

- stable-diffusion.cpp commit 3f8527a46c54ecf4cb4ed6003da8e8982283c73c: MIT;
  vendored GGML commit 89c4413f5da6fb20cc796f16033d37f129be81fd: MIT.
  Original notices: `generation-sd-LICENSE.txt`, `generation-ggml-LICENSE.txt`.
- NVIDIA CUDA runtime 12.8.1: NVIDIA CUDA EULA, `generation-CUDA-EULA.txt`.
- Z-Image Turbo: Apache-2.0; auxiliary encoder/VAE terms are individually
  recorded in the component catalog.
- Krea 2 Turbo: Krea Community License v1 and AUP, including the enterprise revenue
  condition and output-review requirements. Export/copy/open follows manual review.


Original texts are under `Исходники/AIHub/Licenses/texts/generation-*`.
The technical/license research and remaining public-distribution checks are recorded in
`Документы_проекта/Исследования/2026-10-03_Простая_генерация_реализация_и_проверки.md`.

## Screen capture video — minimal bundle, 2026-10-03

NAudio.Core / NAudio.Wasapi 2.3.0: Copyright (c) 2020 Mark Heath, MIT.
Original license: `Исходники/AIHub/Licenses/texts/NAudio-2.3.0-LICENSE.txt`.
Source: https://github.com/naudio/NAudio/tree/v2.3.0.

FFmpeg 8.1.3-lopata-minimal-1: separate executable and replaceable DLLs,
LGPL-2.1-or-later. Minimal source-built codec set, no GPL/nonfree mode.
Original LGPL/GPL2, libvpx/Opus/OpenH264/NVIDIA-header and compiler runtime
notices accompany the binary. Exact upstream archives, complete recipe,
configuration and tool versions are supplied on the same GitHub release.
See `Документы_проекта/Лицензии/Захват_видео_FFmpeg_NOTICE.md` and
`Инструменты/CaptureRuntime/sources.json` for the pinned composition.
The broad BtbN development bundle is no longer shipped.
The bundled `capture.ffmpeg` is distinct from optional downloaded `runtime.ffmpeg`.
## Qdrant 1.19.1 — optional downloaded runtime (2026-09-10)

Qdrant contributors; Apache License 2.0. Official source and Windows binary:
https://github.com/qdrant/qdrant/releases/tag/v1.19.1.
The original upstream LICENSE is retained in `Исходники/AIHub/Licenses/texts/qdrant-LICENSE.txt`
and copied beside the downloaded executable. This runtime is not bundled with the installer.
Retain applicable licenses/notices when redistributing; the separate audit of all native
binary dependencies has not been completed. Pinned artifact hashes and delivery details:
`Тесты/ProcessInfrastructure/README.md`.

Этот файл предназначен для уведомлений о сторонних библиотеках, инструментах, моделях, backends и материалах.

## Runtime-зависимости

### eSpeak NG

- Назначение: локальный синтетический голос ядра AI HUB и отметки слов для синхронного раскрытия текста.
- Версия: `1.52.0`.
- Официальный источник: `https://github.com/espeak-ng/espeak-ng/releases/tag/1.52.0`.
- Лицензия: GPL-3.0-or-later.
- Поставка: `libespeak-ng.dll` и каталог `espeak-ng-data` могут включаться в build/publish AI HUB в папке `VoiceRuntime/eSpeakNG`.
- MSI SHA-256: `7F673C709EA5DD579D3B5EBB98688CC575328A6AB7438D2BC405B88CEDAEAFB9`.
- DLL SHA-256: `E737572DF0A35A32B7BD444537C661C1C916B13B0B91351030C7F1D531307BEB`.
- Исходный код соответствующей версии доступен в официальном репозитории по тегу `1.52.0`.
- eSpeak NG используется только для голоса ядра. Будущие реалистичные голоса моделей-инструментов являются отдельной системой.

### System.Speech

- Назначение: доступ AI HUB к установленным Windows SAPI-голосам и событиям произнесённых слов.
- Версия: `10.0.9`.
- Источник: NuGet `System.Speech`, Microsoft.
- Лицензия: MIT.
- Поставка: библиотека включается в build/publish AI HUB как программная зависимость.

### DocumentFormat.OpenXml

- Назначение: создание итоговых документов executor-сессии в формате DOCX.
- Версия: `3.5.1`.
- Источник: NuGet `DocumentFormat.OpenXml`, Microsoft.
- Лицензия: MIT.
- Поставка: библиотека и её программная зависимость `DocumentFormat.OpenXml.Framework` включаются в build/publish AI HUB.
- Ограничение: AI HUB создаёт файл только по явной команде пользователя и не запускает внешнее приложение автоматически.

### Встроенный набор работы с файлами

Следующие NuGet-библиотеки включаются в build/publish AI HUB:

| Пакет | Версия | Назначение | Лицензия |
|---|---:|---|---|
| ClosedXML | 0.105.0 | XLSX/XLSM | MIT |
| PdfPig | 0.1.15 | PDF | Apache-2.0 |
| SharpCompress | 1.0.0 | Архивы | MIT |
| CsvHelper | 33.1.0 | CSV/TSV | Apache-2.0 или MS-PL |
| AngleSharp | 1.5.2 | HTML/SVG DOM | MIT |
| Markdig | 1.3.2 | Markdown | BSD-2-Clause |
| YamlDotNet | 18.1.0 | YAML | MIT |
| MimeKit | 4.17.0 | EML/MIME | MIT |
| MailKit | 4.17.0 | Read-only IMAP access | MIT |
| Microsoft.Data.Sqlite | 10.0.10 | SQLite | MIT |
| SQLitePCLRaw.bundle_e_sqlite3 | 2.1.12 | Нативный SQLite runtime | Apache-2.0; SQLite public domain |

Источником пакетов служит официальный NuGet. AI HUB использует их только для
локальной обработки и read-only просмотра; макросы, внешняя навигация и
исполнение вложений не включаются.

### Необязательные загружаемые компоненты

Каталог AI HUB может после явного подтверждения пользователя скачать отдельные
runtimes обработки (Temurin JRE, Apache Tika, ImageMagick, Tesseract, FFmpeg,
LibreOffice, whisper.cpp и Whisper model) и программные просмотрщики (WebView2,
PDF.js, EPUB.js, LibVLC, OpenSeadragon, Babylon.js, AvalonEdit). Они не входят в
обычный publish. Их источники, версии, размеры и лицензии закреплены в
`ТЗ/2026-07-24_каталог_компонентов_и_загрузка_возможностей.md` и
`Документы_проекта/REESTR.md`.

### RHVoice и голосовые профили

- Назначение: необязательная альтернативная читалка ядра `Просто ИИ голос` и временная озвучка исполнителя «Режима неопределённости».
- RHVoice используется как отдельно установленный Windows SAPI-компонент; движок, установщики и голосовые данные не включаются в обычный publish AI HUB.
- Текущие профили ядра: русский `Aleksandr` 4.2.2 и английский `Slt` 4.1.2. Профили исполнителя текущего сценария: русский `Elena` 4.3 и английский `Bdl` 4.1.
- Установка выполняется отдельным скриптом `Инструменты/setup-rhvoice.ps1` из официальных GitHub releases; SHA-256 каждого setup-файла закреплён в скрипте.
- RHVoice C API объявлен как LGPL-2.1-or-later; репозиторий RHVoice также помечен лицензией GPL-2.0. Профили `Slt` и `BDL` основаны на CMU voices.
- До отдельной юридической проверки запрещено включать установщики или voice data RHVoice в поставку AI HUB; они остаются внешней системной установкой.

## AI-модели

### Qwen3 8B GGUF

- Назначение: основное ИИ-ядро AI HUB.
- Источник: Hugging Face `Qwen/Qwen3-8B-GGUF`.
- Файл: `Qwen3-8B-Q4_K_M.gguf`.
- Формат: GGUF, квантизация Q4_K_M.
- Лицензия: Apache-2.0.
- Размер: `5027783488` байт, около 5.03 ГБ.
- Поставка: не включается в установщик AI HUB; скачивается отдельно пользователем через программу в выбранную папку моделей.
- Проверка целостности: SHA-256 `d98cdcbd03e17ce47681435b5150e34c1417f50b5c0019dd560e4882c5745785`.

### Qwen3 0.6B GGUF

- Назначение: тестовый artifact для проверки web-download инструмента и сценария `core_tool_test`.
- Источник: Hugging Face `jc-builds/Qwen3-0.6B-Q4_K_M-GGUF`.
- Файл: `Qwen3-0.6B-Q4_K_M.gguf`.
- Формат: GGUF, квантизация Q4_K_M.
- Лицензия: Apache-2.0.
- Размер: `396705472` байт, около 397 МБ.
- Проверка целостности: SHA-256 `ac2d97712095a558e31573f62f466a3f9d93990898b0ec79d7c974c1780d524a`.
- Поставка: не включается в установщик и не публикуется в GitHub; скачана в пользовательскую папку результатов `AI_HUB/Tools/Web/Downloads` для теста инструментов.

### SmolVLM2 2.2B Instruct GGUF

- Назначение: необязательный внутренний модуль смыслового описания изображений для Песочницы и будущих профильных сценариев.
- Источник: Hugging Face `ggml-org/SmolVLM2-2.2B-Instruct-GGUF`, закреплённая ревизия `1bc3c9f74ceafd4c8d4411cc9cf188bba3798f91`.
- Модель: `SmolVLM2-2.2B-Instruct-Q4_K_M.gguf`, размер `1112602656` байт, SHA-256 `0cf76814555b8665149075b74ab6b5c1d428ea1d3d01c1918c12012e8d7c9f58`.
- Проектор: `mmproj-SmolVLM2-2.2B-Instruct-Q8_0.gguf`, размер `592523200` байт, SHA-256 `ae07ea1facd07dd3230c4483b63e8cda96c6944ad2481f33d531f79e892dd024`.
- Формат: GGUF, мультимодальный запуск через `llama-server` с отдельным `--mmproj`.
- Лицензия: Apache-2.0 согласно карточке модели.
- Поставка: не включается в установщик и репозиторий; оба файла скачиваются внутри AI HUB только после подтверждения пользователя и проходят проверку SHA-256.
- Ограничение: модель возвращает наблюдаемое описание изображения, но не заменяет OCR, редактор изображений и идентификацию личности.

### Kimi-VL-A3B-Thinking-2506 GGUF

- Назначение: визуальный аналитик Среднего комплекта сценария `Анализ изображений`.
- Источник GGUF: Hugging Face `ggml-org/Kimi-VL-A3B-Thinking-2506-GGUF`, закреплённая ревизия `e7dcd093335f922a057772febc7ab27eda985b40`.
- Исходная модель: `moonshotai/Kimi-VL-A3B-Thinking-2506`, ревизия `aa1730989e7558695b44ee493623e03bd325a994`.
- Модель: `Kimi-VL-A3B-Thinking-2506-Q4_K_M.gguf`, размер `10540747680` байт, SHA-256 `72253d82d21c546587139dfd12597d491c25a13c6540d2ce18ca1581967338c5`.
- Проектор: `mmproj-Kimi-VL-A3B-Thinking-2506-Q8_0.gguf`, размер `618098624` байт, SHA-256 `5af5e5fc0ad5e2348f5227ddfa97e9241d453020c149dbe0e920ed603189ca15`.
- Лицензия: MIT у исходной модели Moonshot AI. API карточки GGUF-репозитория не сообщает отдельное поле лицензии, поэтому перед публичной поставкой нужна повторная юридическая проверка преобразованного артефакта.
- Поставка: файлы не входят в Git и установщик; AI HUB скачивает их только после явного подтверждения пользователя. Модель и projector считаются одной составной установкой и удаляются вместе.
- Проверка: статус готовности требует размера, SHA-256 и непустого ответа на встроенное тестовое изображение через `llama.cpp b9442`. Реальный тяжёлый smoke-test в ходе реализации не запускался.

### Microsoft Florence-2-large-ft

- Назначение: общая профильная модель Среднего и будущего Тяжёлого комплектов анализа изображений.
- Источник: Hugging Face `microsoft/Florence-2-large-ft`, закреплённая ревизия `4a12a2b54b7016a48a22037fbd62da90cd566f2a`.
- Формат: Transformers/Safetensors; основной файл `model.safetensors`, размер `1540980506` байт, SHA-256 `8b4e610c952eef90a836c56cda0f398a672a3a6ca7b4d96b0e09a86dee42e2c3`.
- Дополнительные закреплённые файлы (имя / байты / SHA-256):
  - `config.json` / `2445` / `fa081841369aa9c6e42faf5c52368d673b561e2c5f8fa03d1256e7408cb4130e`;
  - `configuration_florence2.py` / `15125` / `653bafddc9651eaff1583a16db4a2bb27d33ec7d541dfab7201aaa4ecaa1cfbf`;
  - `generation_config.json` / `51` / `30e9865458ecc8ee931eeeb43f44f1d169c5ab95be39e0072142a7a6b8f31990`;
  - `modeling_florence2.py` / `127415` / `5bb7aa72c6ba62e96e1bbae6bc1aaf7b4e8e28cdfc62e670de3d5b67eeab1fdf`;
  - `preprocessor_config.json` / `806` / `2f5921bbc53c7cc04251e1027b45b1cec726276be6db23d1bb40641bfbe2cf29`;
  - `processing_florence2.py` / `46372` / `4bd7158536cbf1c7891fc8efd94437d79fd09f07f539c7398fab8a885d7d8bca`;
  - `tokenizer.json` / `1355863` / `847bbeab6174d66a88898f729d52fa8d355fafe1bea101cf960dd404581df70e`;
  - `tokenizer_config.json` / `34` / `79ffcf43af8ebda99d165f61d243180da2e2639952e41e71e11611c18770489c`;
  - `vocab.json` / `1099884` / `394fdc63c71aabe0a9b97117f5d62fb5fcc4d59b2b3ea929a3929e6a53217b3c`.
- Лицензия: MIT.
- Поставка: десять обязательных файлов не входят в Git и установщик; скачиваются только после подтверждения пользователя. Дублирующий `pytorch_model.bin` не скачивается.
- Безопасность runtime: закреплённый custom code загружается только из локальной папки с `local_files_only`, `HF_HUB_OFFLINE=1` и `TRANSFORMERS_OFFLINE=1`.
- Проверка: готовность требует непустого результата локального smoke-check. 24 августа 2026 года реальный offline smoke-check успешно загрузил веса, обработал тестовое изображение и сгенерировал непустой ответ. `flash_attn` для CPU-пути необязателен и не установлен; временный Python runtime не является готовой релизной поставкой.

### BAAI bge-reranker-v2-m3

- Назначение: будущая вспомогательная модель интернет-инструмента для выбора более подходящих результатов поиска.
- Источник: Hugging Face `BAAI/bge-reranker-v2-m3`.
- Формат: `safetensors` + tokenizer/config файлы.
- Лицензия: Apache-2.0.
- Commit: `953dc6f6f85a1b2dbfca4c34a2796e7dde08d41e`.
- Размер: `2293242108` байт, около 2.29 ГБ.
- Поставка: не включается в установщик и не публикуется в GitHub; скачивается AI HUB после основного ядра в выбранную пользователем папку моделей.
- Текущее подключение: только автоскачивание, manifest `tool-model.json` и отображение в F12 как служебной модели без запуска.

## Developer tooling

### MSTest.Sdk

- Назначение: запуск автоматических тестов AI_HUB.
- Версия: `4.2.3`.
- Источник: NuGet `MSTest.Sdk`, Microsoft/MSTestFramework.
- Лицензия: MIT.
- Поставка: используется только при разработке и не включается в runtime или установщик.

## Backends

### Qwen2.5-Omni-3B

- Назначение: единая модель зрения, редактуры и озвучивания Тяжёлого
  режима `Анализа изображений`.
- Источник: Hugging Face `Qwen/Qwen2.5-Omni-3B`.
- Ревизия: `f75b40e3da2003cdd6e1829b1f420ca70797c34e`.
- Лицензия: Qwen Research License Agreement; разрешено только
  некоммерческое исследовательское и оценочное использование. Файл `LICENSE`
  входит в управляемый manifest модели.
- Поставка: веса не входят в Git, publish или установщик; загружаются
  отдельно только после подтверждения пользователя. Heavy принимает checkpoint
  только при полном размещении на CUDA GPU; CPU/disk offload запрещён.
- Проверка: в каталоге AI HUB закреплены 16 файлов, включая 3 shards весов;
  их общий размер `11989065629` байт, размеры и SHA-256 закреплены отдельно.
  Новая модель ещё не скачана; проверка vision и Talker остаётся на
  пользовательской приёмке.

### Python Qwen2.5-Omni Heavy runtime

- Назначение: изолированный native Windows worker через CUDA PyTorch, Transformers,
  Accelerate и `qwen-omni-utils`.
- Проверенные прямые версии: Python `3.12.10`; PyTorch/Torchvision/Torchaudio
  `2.11.0+cu130 / 0.26.0+cu130 / 2.11.0+cu130`; Transformers `5.16.1`;
  Accelerate `1.14.0`; `qwen-omni-utils 0.0.9`; NumPy `2.5.2`;
  SoundFile `0.14.0`; audioread `3.1.0`.
- Лицензии: Python PSF; PyTorch/Torchvision/Torchaudio BSD-style;
  Transformers/Accelerate/qwen-omni-utils Apache-2.0; NumPy BSD-3-Clause;
  SoundFile BSD-3-Clause; audioread MIT.
- Поставка: среда `Runtime/Python/qwen3-omni/.venv` не входит в Git и установщик.
- Подготовка: `Инструменты/setup-qwen-omni-runtime.ps1`; скрипт и CUDA-probe
  были успешно выполнены 2026-08-29 для прежнего Qwen3-контура; импорт классов
  Qwen2.5-Omni проверен 2026-08-30 без переустановки среды. Перед будущим распространением готового архива
  среды отдельно проверить и приложить notices всех транзитивных пакетов.

### llama.cpp

- Назначение: первый локальный backend для debug-проверки GGUF-моделей через `llama-cli.exe`.
- Источник: GitHub `ggml-org/llama.cpp`, release `b9442`.
- Runtime-папка: `Runtime/Backends/llama.cpp/b9442/win-cuda-12.4-x64`.
- Лицензия: MIT.
- Поставка: runtime-файлы скачаны локально для разработки и не публикуются в GitHub; решение о включении в будущий установщик нужно принимать отдельным ТЗ.
- Использованные архивы:
  - `llama-b9442-bin-win-cuda-12.4-x64.zip`, SHA-256 `77d78a1d7a1d80e051c3b43db64c0433b97d11fe12f525ddfa50302f726515f1`;
  - `cudart-llama-bin-win-cuda-12.4-x64.zip`, SHA-256 `8c79a9b226de4b3cacfd1f83d24f962d0773be79f1e7b75c6af4ded7e32ae1d6`.
- Проверка: после восстановления полного набора DLL `llama-server.exe` стартует, `/health` отвечает `ok`, `/v1/chat/completions` возвращает ответ Qwen3 8B.
- Ограничение: для Qwen3 server-запуск требует `--reasoning off`, иначе OpenAI-compatible поле `message.content` может быть пустым из-за thinking-режима.

### chatllm.cpp

- Назначение: локальный visual-runtime Kimi-VL Среднего комплекта.
- Версия: release `v24`, commit
  `f5f1d25365fb59447eb58994030c5acd492fcd53`.
- Источник: GitHub `foldl/chatllm.cpp`.
- Лицензия: MIT; текст лицензии поставляется вместе с runtime-файлами.
- Runtime-папка: `Runtime/Backends/chatllm.cpp/v24/win-x64`.
- Архив Windows x64: SHA-256
  `F92F48325E4B1351FBED6BD434E07F656B67CB535B36A14E608EF88C773DAF91`.
- Ограничение: используется CPU-профиль; GPU-offload не считается проверенным
  продуктовым режимом.

### ImageMagick

- Назначение: приватное декодирование и подготовка изображений внутри
  `chatllm.cpp`; глобальная установка в Windows не выполняется.
- Версия: `7.1.2-30`, portable Q16-HDRI x64.
- Источник: официальный release ImageMagick.
- Лицензия: ImageMagick License; лицензионные файлы находятся в приватной
  runtime-папке.
- Архив: SHA-256
  `D98471F5EC9D87E222C69C8C28C98FE6665DAB76CD3EF752C5E4DE785BE553BE`.

### Python reranker runtime

- Назначение: временный dev-runtime для запуска `BAAI/bge-reranker-v2-m3` в web-search rerank слое.
- Runtime-папка: `Runtime/Python/reranker/.venv`.
- Основные пакеты:
  - Python 3.12.10 — PSF License;
  - PyTorch `2.12.0+cpu` и Torchvision `0.27.0+cpu` — BSD-style licenses;
  - Pillow `12.3.0` — HPND License;
  - Transformers `4.41.2`, Tokenizers `0.19.1` — Apache-2.0;
  - timm `1.0.28` — Apache-2.0;
  - einops `0.8.2` — MIT;
  - Safetensors `0.7.0` — Apache-2.0.
- Поставка: runtime-папка локальная, не публикуется в GitHub и не включается в установщик.
- Ограничение: это временный dev-слой; Florence использует совместимый с закреплённой ревизией runtime и только локальный проверенный custom code. Перед релизом нужно оформить управляемую поставку или заменить на более компактный backend.

## Внешние сетевые сервисы

### ipwho.is / ipwhois.io

- Назначение: примерное автоматическое определение местоположения пользователя по IP для скрытого служебного контекста AI-ядра.
- Endpoint: `https://ipwho.is/?lang=ru`.
- Источник документации: `https://ipwhois.io/documentation`.
- Поставка: не включается в программу; используется как внешний HTTPS-запрос.
- Хранение: AI HUB сохраняет только примерное место, страну/регион/город, timezone и координаты, если сервис их вернул; сам IP-адрес не сохраняется.
- Ограничения: free endpoint без API-ключа имеет fair-use limit; если сервис недоступен, AI HUB продолжает работу без местоположения. Перед публичным/коммерческим релизом нужно пересмотреть условия использования или заменить провайдера.

### DuckDuckGo Lite

- Назначение: первый dev-провайдер web-поиска для проверки Tool Gateway без API-ключа.
- Endpoint: `https://lite.duckduckgo.com/lite/?q=...`.
- Поставка: не включается в программу; используется как внешний HTTPS-запрос.
- Ограничения: текущая интеграция парсит HTML и подходит для ранней проверки, но перед публичным релизом нужно заменить или юридически/технически подтвердить выбранный search provider.

## Правило обновления

При добавлении зависимости нужно указать:

- название;
- назначение;
- версия;
- источник;
- лицензия;
- тип: runtime-зависимость, developer tooling, внешний инструмент, встроенная библиотека, AI-модель или backend;
- можно ли поставлять вместе с программой;
- особые ограничения.

Основной реестр зависимостей ведётся в `Документы_проекта/REESTR.md`.

## Лицензионный интерфейс 0.1.44-dev

Подготовленные записи и доступные тексты находятся в Licenses внутри приложения.
Дата и источник показаны для каждой записи. Это частичный комплект, не заключение
о полноте соблюдения всех условий. Список незавершённых проверок:
Документы_проекта/Лицензии/2026-09-05_подготовка.md.
Kokoro RU: точный OpenRAIL-текст пока отсутствует; код Apache-2.0, accentuator
декларирует MIT отдельно. Нативный OpenSSL 1.1.1k — OpenSSL AND SSLeay.
## Financial currency names (0.3.6-dev)

The offline currency-name catalog derives Russian and English names from Unicode
CLDR JSON (https://github.com/unicode-org/cldr-json), retrieved 2026-10-01.
Copyright © 2015-2024 Unicode, Inc. Distributed under Unicode License V3;
the original notice is retained in Licenses/texts/data.cldr_UNICODE_LICENSE.txt.
Five missing accounting-unit names are translated separately from the SIX ISO
4217 List One, published 2026-09-17. Codes follow that list, excluding test code
XTS and no-currency code XXX. No exchange rates or conversion data are included.

# Literary source indexing (0.1.88-dev)

Giga-Embeddings-instruct-480M-0826 is separately downloaded from ai-sage, revision 0c94f705aa35719324fb46f7e75b0a5c275da6e4. Its card declares MIT; no separate LICENSE/copyright notice is present in that snapshot. Runeweaver GGUF is separately downloaded from limloop, whose card declares Apache-2.0; complete merge provenance has not been independently audited. Acknowledgement does not replace missing terms or grant additional rights.

The isolated indexing runtime downloads Python 3.12.10, pip 25.3, PyTorch 2.10.0 with CUDA 12.8, and Transformers 5.3.0. Original primary licenses are retained under `Исходники/AIHub/Licenses/texts`; installed packages retain their own notices. NVIDIA terms: https://docs.nvidia.com/cuda/archive/12.8.0/eula/index.html. Transitive versions are recorded in installation reports, with their respective licenses. Models and this runtime are not bundled by this change. Full source URLs and review notes are in the component license catalog.

## Screenshot utility (0.3.11-dev)

SkiaSharp and SkiaSharp.NativeAssets.Win32 3.119.4 are bundled for CPU WebP
encoding and ordinary image scaling. MIT license and original copyright
notices are retained in `Исходники/AIHub/Licenses/texts/SkiaSharp_3.119.4_LICENSE.txt`
and `SkiaSharp.NativeAssets.Win32_3.119.4_LICENSE.txt`. The complete native
third-party notice file is `SkiaSharp.NativeAssets.Win32_3.119.4_THIRD-PARTY-NOTICES.txt`
in the same directory. These include upstream Skia/libwebp and other applicable
notices; the application license catalog and installer texts contain them.
Package source: https://github.com/mono/SkiaSharp (version 3.119.4).

The capture module calls Windows-provided WGC and Direct3D11 interfaces.
Microsoft.Windows.SDK.NET and WinRT.Runtime assemblies are not bundled by this
feature. PNG/JPEG use Windows/WPF codecs. No GIF/video encoder is bundled yet.


## YuE2 Studio headless runtime (0.4.22-dev)

Pinned YuE2 Studio v3.4.0 source 9125be3cf9ba720ac439a81cd09ff8bcc2a00368
and native yue2.cpp 1141479c725b803a3649c900fd3e6fcb27f6f595.
The LOPATA patch supplies explicit managed model paths; it does not replace generation logic.
The runtime retains Studio-source.zip, Cargo.lock, the patch, CargoSources, CargoLicenses,
original LAME LGPL text, native MIT notices, NVIDIA and Microsoft terms.
Registry sources include MPL-covered files and LAME 3.100 sources for rebuilding/relinking.
See Инструменты/MusicStudio/README.md and the central music-studio-entries.json catalog.
Optional ASR models, soundfonts, React/Tauri UI and training resources are not installed.
The separately downloaded decoder companion v9 declares CC BY-NC 4.0; its pinned model
card and the full standard legal text are retained. No extra commercial rights are granted.

## ACE-Step 1.5 XL Turbo integration (2026-10-08)

Unmodified official source, MIT, commit ca1e85fe9430179831e6bc6be790c332190a3866,
is retained in Runtime/MusicAce and verified by a SHA256 manifest. LOPATA's
process adapter calls the upstream API; it does not implement model inference.
Model/companions and 88 pinned Python wheels are installed separately through
the managed downloader. Original wheel copyright/LICENSE/NOTICE extracts are
retained in Licenses/texts/ace-*.txt and covered by music-ace-entries.json.
Qwen companion components additionally use Apache-2.0. PyTorch hardware packs
keep their existing separate terms. No vLLM, flash-attn or training dependencies
are supplied. See Документы_проекта/ACE_XL_Turbo_4B_паспорт.md for revisions,
sources, integration boundaries and what has actually been verified.
# DiffRhythm 2 integration (2026-10-09)

Pinned ASLP-lab author Space source 0563fcec4bdf42ca33f6e76ebe9949429d07bf00
is retained in Runtime/MusicDiffRhythm/source.zip with per-file hashes. Author
sampling and BigVGAN are unchanged. LOPATA provides offline local loaders,
owned process control, deferred eSpeak voice initialization for Windows,
and a separately disclosed experimental Russian frontend authorized by the user.
Original EN/ZH processing is retained. Russian phoneme approximations are recorded
in execution metadata; unsupported phones fail explicitly.
DiffRhythm is Apache-2.0; BigVGAN/HiFiGAN and MuQ code use MIT.
MuQ/MuLan weights use **CC BY-NC 4.0**, restricting this supplied bundle to
noncommercial use under those terms; no additional rights are granted.
Original notices for 97 pinned Windows wheels and MuQ/Jieba source are retained
in Licenses/texts/diff2-*.txt and music-diffrhythm-entries.json. LangSegment from
the Space states py3langid/BSD provenance; its unavailable original fork was not
independently verified. eSpeak and shared Torch packs keep their separate terms.
See Документы_проекта/DiffRhythm2_паспорт.md and Инструменты/MusicDiffRhythm/README.md
for precise revisions, reproduction and the limits of runtime verification.

## HeartMuLa integration (2026-10-10)

heartlib 5858ca8f1ffe58d62be7c007ea55f1033c5ca456, HeartMuLa-oss-3B-happy-new-year
41f6fc68490e11dc43fdabaa6b5767946408c903, HeartCodec-oss-20260123
f889dab0532cfa4bf459f2a3367eb6d346b8eeda and HeartMuLaGen tokenizer/config
2e18e01702011f4f7dc8642b6260967df62417ea declare Apache-2.0.
The original author source and Apache license ship in MusicHeartMuLaRuntime/source.zip.
Weights and the 91 pinned Python wheels are separate managed downloads; no model
weights are bundled. Original dependency licenses/notices and the package inventory
ship as Licenses/texts/heartmula-*; dependency terms apply independently.
The Windows adapter uses eager execution, device-aware release and soundfile WAV
writing, preserving the author sampler and codec. See the model passport for test
coverage and limitations. The shared managed Torch runtime has its own terms.

## VK community icon

The VK icon in the About window is adapted from Simple Icons, CC0-1.0.
Source: https://github.com/simple-icons/simple-icons/blob/a844e581a1874bcb2729cef99ab10b36b24fe9ca/icons/vk.svg
Original license: `Исходники/AIHub/Licenses/texts/simple-icons-CC0.txt` (bundled as `Licenses/texts/simple-icons-CC0.txt`).
Checked: 2026-10-10. Only the VK icon geometry is used; no Simple Icons library is included.
VK is a trademark of its respective owner. This icon identifies a link to the LOPATA community.

The YouTube channel icon in the About window uses geometry from the same Simple Icons revision (CC0-1.0).
Source: https://github.com/simple-icons/simple-icons/blob/a844e581a1874bcb2729cef99ab10b36b24fe9ca/icons/youtube.svg
The original CC0 license is already bundled as `Licenses/texts/simple-icons-CC0.txt`.
Checked: 2026-10-17. No icon library is included. YouTube is a trademark of Google LLC;
the icon identifies the LOPATA channel link and does not indicate endorsement.

# GigaAM Multilingual v2 — song transcription and alignment (2026-11-30)

The shared music analyzer uses the official GigaAM source revision `e9bbf2e773eedd217c6f0d3b89b9728c41332b7d`, Multilingual v2 RNN-T checkpoint, its two tokenizers, and the upstream speech activity detector. These components use the MIT terms included in `Licenses/texts/gigaam-source-e9bbf2e773ee-LICENSE.txt`. The existing Python package and library notices below continue to apply. Application preparation downloads the pinned files from the upstream sources listed in the component catalog.

# GigaAM v3 CTC — historical music line alignment (2026-10-14)

GigaAM source revision `7447938d791c4f3e643386ee22c33777004293a5` and original v3 CTC weights are MIT licensed, copyright GigaChat Team. This local alignment component was used by the music workspace before migration to Multilingual v2. Generator licenses remain unchanged. Original additional packages: Hydra 1.3.2 (MIT), OmegaConf 2.3.0 and ANTLR 4.9.3 (BSD-3-Clause), SoundFile 0.13.1 (BSD-3-Clause) with separately loaded libsndfile 1.2.2 (LGPL-2.1-or-later), CFFI 2.0.0 (original MIT-family LICENSE), pycparser 2.23 (BSD-3-Clause), SentencePiece 0.2.1 (Apache-2.0 with protobuf-lite notice), TorchAudio 2.10.0+cpu (BSD-2-Clause). Python/PyTorch CPU retain their existing upstream notices.

The immutable runtime is not modified by pip. Unmodified upstream archives, hashes, and complete installed payload manifests are recorded in `Tools/music-lyrics-components.json`. Original notices are in `Licenses/texts/gigaam-*` and optional entries in `Licenses/catalog.json`; existing component acknowledgement hashes are preserved. SoundFile/libsndfile corresponding sources: https://github.com/bastibe/python-soundfile/tree/0.13.1 and https://github.com/libsndfile/libsndfile/tree/1.2.2. LGPL modification and replacement rights are retained. See `Документы_проекта/Лицензии/GigaAM_караоке_2026-10-14.md` for the delivery audit and source links. No audio upload is required.

## 15.10.2026 — браузерный коллега в музыкальном чате

Microsoft.Web.WebView2 SDK 1.0.4258.31 (NuGet, BSD-3-Clause): встроенная библиотека WPF, оригинальные LICENSE/NOTICE пакета в Licenses/texts/WebView2-SDK-*.txt. Runtime отдельный, используется существующий viewer.webview2 и его условия/каталог; установленная версия не хардкодится. Optional SDK/service entries подготовлены штатным prepare-license-catalog.ps1 -AppendEntries; прежние Terms, installer.txt и installer-receipt.json не меняются, потому что Basic-состав не расширен. Внешний service.alice-chat — штатный облачный чат, не локальная модель/веса/API Search. Условия https://yandex.ru/legal/alice_chat/ru/ проверены 15.10.2026, отражены ограничения контента/защиты и неизвестность специального разрешения автоматизации без юридической гарантии.

Операция музыкального чата остаётся вспомогательной по действующему контракту BeginAuxiliary: выбранная локальная модель последовательно готовит вопрос и итог, browser ожидание находится внутри того же cancel/exit lifecycle. Скрытие встроенного окна сохраняет профиль; выход/отмена не запускают незаметный повтор неизвестной отправки. Практическая приёмка пользователем впереди; отсутствующий runtime и требование действий сайта не блокируют локальный режим. Новый тег music_poetry_search ведёт во вход музыкального сценария. Отдельные стенды не создаются по команде пользователя.


## Versioned native engine sets (2026-10-18; 0.5.78-dev)

Set 001 (2026-10-17) preserves llama.cpp b9442, stable-diffusion.cpp master-929
and the previously documented Studio v3.4.0 headless runtime. Set 002
(2026-10-18) adds these pinned versions; earlier notices remain applicable to 001:

- llama.cpp v0.7.0 / b11669, source `620d2225cc436ab0b001e3200e590e3b286ef9ab`:
  MIT. The supplied `libomp.dll` has the original Apache-2.0 with LLVM Exceptions
  text in `LICENSE-LLVM-OpenMP`; do not infer an LLVM release number from its DLL
  product-version field. Microsoft runtime and other dependency notices are retained.
- stable-diffusion.cpp master-973, source `f0aac524d3f29140e60ba78f3cfb16d6acea87db`:
  MIT, with original BSD and other dependency notices preserved. The pinned CUDA
  12.8.1 package uses NVIDIA CUDA EULA and its included third-party terms;
  Microsoft runtime and Vulkan loader terms remain separate.
- YuE2 Studio `v3.6.0-lopata-paths-1`, source
  `c3e214f3a65f3f56c18e107127ebd2ebad5150ad`, with yue2.cpp
  `c8516dbf44d660cca40d3f420c67063e37ec8258`: Studio/yue2.cpp MIT.
  Retained dependency terms include MIT, Apache-2.0, MPL-2.0, LGPL, BSD, CC0,
  NVIDIA and Microsoft terms. `Studio-source.zip`, `Cargo.lock`, `CargoSources`,
  `CargoLicenses`, the explicit-path patch and LAME 3.100 corresponding sources
  remain in the set. The original LAME LGPL v2 text and rebuilding/relinking
  materials are retained; dependency rights are not replaced by LOPATA's license.

New license catalog entries are `native-engine-002-entries.json` and
`music-studio-002-entries.json` under `Исходники/AIHub/Licenses`; complete text
aggregates are `texts/engine-set-002-llama-NOTICES.txt`,
`texts/engine-set-002-sd-NOTICES.txt` and `texts/music-studio-002-NOTICES.txt`.
The immutable payloads also retain their own original notices and source materials.
Model weights and chatllm.cpp v24 are unchanged. Decoder companion v9 remains
separately governed by CC BY-NC 4.0; no additional model rights are granted.

Delivery separates signed `lopata-files.json` (legacy-safe first update) from
`lopata-fresh-files.json` (current set only), plus independently downloadable signed
set manifests and ZIP packages. Older sets and their notices are retained for
rollback. An older mini installer does not understand the fresh-manifest route
and may also download the legacy flat Studio; the current mini installer uses
only the fresh installation payload. These artifacts are prepared locally;
this notice does not claim publication, an installer rebuild or remote installation.
See `Инструменты/EngineSets/README.md` for the delivery contract.

## Book conversion — 0.5.80-dev (19 October 2026)

The simple book utility uses the complete official calibre 9.16.0 Windows x64
portable distribution (9 October 2026), GPL-3.0 with the original third-party
terms retained in its bundle. The corresponding unmodified source archive
`calibre-9.16.0.tar.xz`, COPYRIGHT and provenance are copied to BookConverterRuntime
with the binaries. Download/source pins and file verification are documented in
`Инструменты/BookConverter/README.md` and `Тесты/BookConverterStand/Runtime_и_лицензии.md`.
The catalog acknowledgement is `books.calibre`; full original LICENSE/COPYRIGHT
are in `Исходники/AIHub/Licenses/texts/books-calibre-*`.

Legacy DOC and ODT output use discovered LibreOffice or explicit preparation of
26.2.4.2 from The Document Foundation's official archive. The acknowledgement
remains `runtime.libreoffice`. Its original license.txt and NOTICE are retained as
`books-libreoffice-license.txt` and `books-libreoffice-NOTICE.txt`; component terms
are not replaced by the application's license. The existing inaccessible stable
download address and incorrect size were corrected to the pinned archive package.

Direct paths reuse the existing OpenXml, PdfPig, SkiaSharp, Windows PDF/WIC,
AngleSharp, Markdig, SharpCompress, XML and ZIP dependencies with their existing
terms. EPUBCheck 5.4.0, Temurin JRE and lxml are isolated stand validators; they
are not added as application runtime requirements. No AI model is used by this
conversion stage. No new installer or public release is claimed by this notice.


## LibreOffice bundled document converter (20.10.2026)

LOPATA 0.5.85-dev includes the unmodified LibreOffice 26.2.4.2 Windows x64
administrative image in BookOfficeRuntime, with its original license.txt, NOTICE,
credits and third-party notices. The administrative MSI is not needed at runtime.
Original System64 VC runtime libraries are also copied beside soffice for app-local
loading; their original licenses remain applicable. No system office installation
is performed. The program no longer downloads this book conversion component.

Corresponding source and build information: Licenses/texts/books-libreoffice-sources.txt,
https://downloadarchive.documentfoundation.org/libreoffice/old/26.2.4.2/ and
https://www.libreoffice.org/licenses/ . LibreOffice and its dependencies retain
their own licenses; this notice does not replace them.


## Smart book conversion — 0.5.87-dev (2026-10-20)

PaddleOCR-VL1.6 and PP-DocLayoutV3 use pinned official PaddlePaddle artifacts (Apache-2.0).
OvisOCR2 is by ATH-MaaS; the selected GGUF quantization is by bartowski (Apache-2.0).
The existing Qwen core and Alpha/Beta retain their existing notices.
Private CPython3.12.10 and pinned PaddleOCR3.6.0/Paddle3.2.1/PaddleX3.6.1 dependencies
are acquired only through the application's license/download preparation. Ovis uses
CPython and Pillow12.1.1. No shared Python installation is modified.
Original transitive notices: Исходники/AIHub/Licenses/texts/book-smart-python-wheels-NOTICES.txt;
PSF and Pillow originals are in the same license directory. Exact URLs, versions,
sizes and SHA-256: Исходники/AIHub/Tools/BookSmart/windows-cp312-wheel-lock.json.
The bundled calibre/QtSvg rasterizer retains its existing GPL-3.0 notices/source delivery.
Original per-distribution notices remain in the private installed runtime.

## Optional Audio Sliders weights (2026-10-21)

Author: takakhoo. Model card declares MIT. Source:
https://huggingface.co/takakhoo/audio-sliders/tree/f48387abdb1982129cc1e41b99e8bb564e04b107
Twelve text sliders are optional downloads, not bundled weights. A separate
copyright notice was not published. Terms and credit are retained in
`Исходники/AIHub/Licenses/texts/music-lora-audio-sliders-MIT.txt`.
LOPATA adapts the artifact layout locally without changing original weights or
the official ACE sampler; model conditions still apply. Layout reference:
https://github.com/takakhoo/audio-diffusion-control/blob/2daefac5b7a90e52929f3f17143943424a83920d/audiosliders/lora.py

## Retired experiment: OmniSVG — removed in 0.6.7-dev

OmniSVG official source: https://github.com/OmniSVG/OmniSVG/tree/308b49b3e3df29c8b5424bbaa7f1f7c6ff218e8d
Apache License 2.0. DeepSVG: https://github.com/alexandre01/deepsvg/tree/1c14fc3788d861cbfeba69e09b9cab6acd432361
MIT License, Copyright (c) 2020 Alexandre Carlier. Original licenses, NOTICE and the
LOPATA lazy-import patch are retained in the development backup of the retired
experiment. OmniSVG weights, model cards, executable adapter and bundled decoder
were removed at the user's request. No OmniSVG runtime is shipped in 0.6.7-dev.
Existing generated results and diagnostic reports are retained as historical data.
Legacy test-overlay wheels are developer-only; shared Python profiles remain unchanged.


## Song-to-clip / H3 Motion Context Music (optional downloaded source, 2026-10-31)

ComfyUI-H3-Motion-Context-MultiRef by seitanism, NikoDemon80 and contributors,
revision 361624fb406b63eb6694442eac6c895fc1533a70, GPL-3.0:
https://github.com/seitanism/ComfyUI-H3-Motion-Context-MultiRef
Original license: `Исходники/AIHub/Licenses/texts/song-clip-h3-motion-GPL-3.0.txt`.
The optional node source is acquired separately with pinned file hashes; it is
not a replacement license for the shared MiniMax H3, Qwen or ComfyUI components.
The current adapter uses the upstream masked song context and seam generator,
with LOPATA-owned atomic disk checkpoints and serial assembly. It reuses the
existing Ref2VA INT8 / Qwen 32B / VAE bundle. The initial integration uses the
base model at 20 steps without the optional Turbo LoRA; it is not an exact
reproduction of the example's eight-step Turbo profile. No upstream source
is silently patched or distributed as an official MiniMax implementation.

## Song-to-clip / Glitchframe (optional downloaded components, 2026-10-31)

Pinned Glitchframe source: OlaProeis/Glitchframe a9660508fdbbfbc6243f570d71bbd2af8ee5b111,
MIT; bundled fonts have separate SIL Open Font License notices. SDXL base 1.0:
stabilityai/stable-diffusion-xl-base-1.0 462165984030d82259a11f4367a4eed129e94a7b,
CreativeML Open RAIL++-M; use restrictions apply. Isolated Python wheels retain their
individual licenses/notices. Original texts: `Исходники/AIHub/Licenses/texts/song-clip-glitch-source.txt`,
`song-clip-glitch-sdxl.txt`, `song-clip-glitch-libraries.txt`. File-level URLs, sizes and
SHA-256 are pinned in Tools/song-clip-glitch-components.json. These optional terms
use the shared component-license gate. The upstream pipeline is called in a separate
process; its bundled Gradio UI is not started. Downloaded upstream originals are unmodified.


## Song-to-clip / InfiniteTalk on Wan2.1 (optional components, 2026-11-01)

InfiniteTalk: https://github.com/MeiGen-AI/InfiniteTalk (Apache-2.0).
The author-recommended Comfy integration is Kijai/ComfyUI-WanVideoWrapper,
revision 088128b224242e110d3906c6750e9a3a348a659b (Apache-2.0):
https://github.com/kijai/ComfyUI-WanVideoWrapper/tree/088128b224242e110d3906c6750e9a3a348a659b
Wan2.1 I2V GGUF Q4_K_M (city96) and InfiniteTalk Single GGUF Q4_K_M (Kijai),
UMT5 FP8, Wan VAE and CLIP Vision retain the model suppliers' Apache-2.0 terms.
Wav2Vec2 Chinese Base and the Kijai safetensors model cards declare MIT; neither
repository supplies a separate original full copyright notice. This absence is
explicitly recorded; no copyright holder has been invented. Exact source URLs,
revisions, sizes and hashes are in the optional component manifests.

Full Apache terms and per-wheel notices are included in
Исходники/AIHub/Licenses/texts/song-clip-infinitetalk-*. All new components use
the ordinary license gate and ComponentAudit. No arbitrary pip install, cloud
service, credential or implicit model download is used by the worker.
The native sampler and conditioning remain upstream; LOPATA adds input-bound
atomic window checkpointing, exact revision validation and full original-song
assembly. This persistence adapter is a LOPATA modification, not an upstream
claim. No vocal-separation weights without clear license were added.

## Video upscale utility (0.7.22-dev)

The utility bundles an additional, independently audited LGPL FFmpeg 8.1.3
build (lopata-video-upscale-2), using the same original dependency terms as the
existing video FFmpeg build. Build configuration and upstream source are retained
with the runtime; see Инструменты/VideoUpscaleRuntime. No GPL/nonfree FFmpeg
configure flags are enabled. The editor's existing runtime is unchanged.

Optional FlashVSR+ uses upstream T8 ModelHandle (Apache-2.0) and pinned upstream
weights, with a separately downloaded CPython/PyTorch CUDA environment. LOPATA's
adapter handles validated I/O, lossless writing and checkpoints, not a replacement
neural algorithm. Original notices and runtime dependency licences are retained
in Licenses/texts/video-upscale-*. No system Python modification or pip setup runs.

Optional Visual Enhancer CLI v21.0 is acquired directly from its author's official
release, subject to its full custom licence and NVIDIA component terms. It is
not bundled with LOPATA or mirrored. LOPATA neither copies its implementation nor
claims redistribution rights in the experimental NR SDK. The original licence
and THIRD-PARTY-NOTICES are preserved verbatim and presented by the optional gate.

## Living Arcade / Qwen2.5-Coder (optional models, 2026-11-06)

The private experimental game uses the official Qwen GGUF releases:
Qwen/Qwen2.5-Coder-7B-Instruct-GGUF, revision
13fb94bfda8c8cf22497dc57b78f391a9acb426a, under Apache-2.0;
Qwen/Qwen2.5-Coder-3B-Instruct-GGUF, revision
f74adce6aa16316c625447af059dbebe4983757c, under the Qwen Research License.
Exact model files, sizes and SHA-256 hashes are pinned in the managed catalog.
Weights are downloaded separately from the author and remain unmodified.

The 3B agreement defines permitted non-commercial use as research or evaluation;
free distribution of LOPATA does not itself authorize other uses. Commercial use
requires the licensor's separate permission. The game is an experiment in local
procedural game design; the player has no model-material editor or export feature.
This scope does not replace or expand the original licence rights.
Qwen is licensed under the Qwen RESEARCH LICENSE AGREEMENT, Copyright (c) Alibaba Cloud. All Rights Reserved.

The original model-specific LICENSE files and the required 3B attribution notice
are retained under Исходники/AIHub/Licenses/texts/living-arcade-qwen25-coder*.
Both models use the ordinary optional component licence gate and ComponentAudit.
The additive Living Arcade art library retains the complete checked CC0 packs by
Tiny Speck/bart, Jamie Cross, Kenney, mirex and laetissima. Original sources,
licence notices and the CC0 legal code are bundled in Assets/LivingArcade/Library.
Prepared images, animations and Kenney assemblies are identified as adaptations.
Two selected original local Gemma research drawings carry separate model provenance;
they are not marked CC0 or attributed to the CC0 artists. Proprietary game-character
imitations are excluded. See Licenses/texts/living-arcade-art-library-NOTICE.txt.

LOPATA's own GPL-3.0-or-later licence is unchanged. Only bounded validated level
JSON is consumed; generated executable code and arbitrary asset downloads are not run.


## Office text editor

The local DOCX editor uses EigenPal Core 2.35.0 (Apache-2.0), bundled font substitutes and supporting libraries. Component, font and dependency notices ship in [OfficeTextSurface notices](Исходники/AIHub/Licenses/texts/OfficeTextSurface-2.35.0-NOTICES.txt) and alongside the runtime assets.


## Prepared voice notification recordings

RU recordings were generated with Silero v5.6 RU (xenia), EN with KittenTTS 2 (Iris). Model weights are not included in these notification archives. Powered by KittenML. Attribution, original model licence references and provenance are provided in `Исходники/AIHub/Licenses/texts/VoiceNotificationRecordings-NOTICE.txt` and the existing model licence files. These data notices do not replace the project source-code licence.

The Bilibili channel button uses the [Bilibili icon geometry](https://github.com/simple-icons/simple-icons/blob/a844e581a1874bcb2729cef99ab10b36b24fe9ca/icons/bilibili.svg) from the same Simple Icons revision.
The [CC0-1.0 license](https://github.com/simple-icons/simple-icons/blob/a844e581a1874bcb2729cef99ab10b36b24fe9ca/LICENSE.md) is bundled as `Licenses/texts/simple-icons-CC0.txt`.
The icon identifies the channel. The Bilibili trademark belongs to its respective owner.

## Hugging Face icon

The About window uses the official Hugging Face logo to link to LOPATA’s models and research. The bundled PNG comes from the [Hugging Face brand assets](https://huggingface.co/brand). [Original logo](https://huggingface.co/datasets/huggingface/brand-assets/blob/233827f481bf0f0f413795f1f3cd1b131f77e55a/hf-logo.png)

## Neuroconstructor models

The exported model includes selected local weights and their original notices. The model cards for Sentence Transformers paraphrase-multilingual-MiniLM-L12-v2 and OpenAI Whisper Base identify Apache License 2.0. The separate Microsoft OmniParser icon_detect_v3 detector includes its own MIT license. The pinned versions and source locations are listed in the [component catalog](Исходники/AIHub/Licenses/neuroconstructor-entries.json).
