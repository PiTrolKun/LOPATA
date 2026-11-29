param([Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Speech
$cases=Get-Content -LiteralPath (Join-Path $Folder 'fixtures.json') -Encoding UTF8 -Raw | ConvertFrom-Json
$voice=[System.Speech.Synthesis.SpeechSynthesizer]::new()
$voice.Rate=-1
$voice.Volume=90
$format=[System.Speech.AudioFormat.SpeechAudioFormatInfo]::new(16000,[System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen,[System.Speech.AudioFormat.AudioChannel]::Mono)
try {
    foreach($case in $cases.PSObject.Properties) {
        for($i=0;$i -lt $case.Value.phrase.Count;$i++){
            $phrase=$case.Value.phrase[$i]
            $wanted=if($phrase.lang -eq 'ru'){'Microsoft Irina Desktop*'}else{'Microsoft Zira Desktop*'}
            $found=@($voice.GetInstalledVoices() | ForEach-Object {$_.VoiceInfo.Name} | Where-Object {$_ -like $wanted})
            if($found.Count -ne 1){throw "Cannot resolve voice $wanted"}
            $voice.SelectVoice($found[0])
            $target=Join-Path $Folder "$($case.Name)-$i.wav"
            if(!(Test-Path -LiteralPath $target)){
                $voice.SetOutputToWaveFile($target,$format)
                $voice.Speak($phrase.text)
                $voice.SetOutputToNull()
            }
        }
    }
} finally { $voice.Dispose() }
