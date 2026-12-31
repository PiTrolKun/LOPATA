# Rebuild from the extracted pinned audio.cpp source tree, before assigning a new Terms hash.
param([Parameter(Mandatory)][string]$Source)
$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$texts=Join-Path $root 'Исходники\AIHub\Licenses\texts'
$utf8=[Text.UTF8Encoding]::new($false,$true)
$notices=[Collections.Generic.List[string]]::new()
$notices.Add("audio.cpp b677fc9b75177cc4cafb23a0912c0668f74039ee`nhttps://github.com/0xShug0/audio.cpp/tree/b677fc9b75177cc4cafb23a0912c0668f74039ee")
$notices.Add("LOPATA builds the offline CLI with the Demucs family only. The build definition stops after the CLI target. Server, UI, examples and demo assets are not included. The full Apache License 2.0 accompanies this notice.")
foreach ($path in @('LICENSE','external/ggml/LICENSE','external/cJSON/LICENSE','external/libyaml/License',
    'external/utf8proc/LICENSE.md','external/sentencepiece/LICENSE','external/sentencepiece/third_party/absl/LICENSE',
    'external/sentencepiece/third_party/darts_clone/LICENSE','external/sentencepiece/third_party/esaxx/LICENSE',
    'external/sentencepiece/third_party/protobuf-lite/LICENSE')) {
    $notices.Add($path)
    $notices.Add([IO.File]::ReadAllText((Join-Path $Source $path),$utf8).TrimEnd())
}
$framework=Join-Path $Source 'src/framework'
foreach ($path in @('audio/detail/speech_fft_internal.h','text/transliteration/japanese_kana.cpp')) {
    $body=[IO.File]::ReadAllText((Join-Path $framework $path),$utf8)
    $notices.Add($path)
    $notices.Add($body.Substring(0,$body.IndexOf('*/')+2))
}
$notices.Add('text/pronunciation/jieba_segmenter.cpp')
$notices.Add(([IO.File]::ReadAllLines((Join-Path $framework 'text/pronunciation/jieba_segmenter.cpp'),$utf8)[0..24] -join [Environment]::NewLine))
$mit=([IO.File]::ReadAllLines((Join-Path $texts 'llama-hardware-NOTICES.txt'),$utf8)[0..20] -join [Environment]::NewLine)
$notices.Add('external/llama_tokenizer (llama.cpp)')
$notices.Add($mit)
$notices.Add('audio/kaldi_fbank.cpp (transcribe.cpp c87109304c42707867f926fb7b9c378d9f46df8a)')
$notices.Add($mit.Replace('2023-2026 The ggml authors','2026 The transcribe.cpp authors'))
$notices.Add('decoders/ctc_host_decoder.cpp — Copyright (c) 2026 NVIDIA CORPORATION & AFFILIATES. All rights reserved. Apache-2.0.')
$notices.Add('text/TN/hindi.cpp — CLDR 48 hi spellout-cardinal, Copyright 1991-2025 Unicode, Inc.')
$notices.Add([IO.File]::ReadAllText((Join-Path $texts 'diff2-b4c0ae8ef04f-babel--babel--locale-data--LICENSE.unicode.txt'),$utf8))
[IO.File]::WriteAllText((Join-Path $texts 'music-separation-NOTICES.txt'),
    (($notices -join ([Environment]::NewLine * 2)).TrimEnd().ReplaceLineEndings([string][char]10) + [char]10),$utf8)
