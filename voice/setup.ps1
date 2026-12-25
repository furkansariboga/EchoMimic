# Installs the local voice program for a host on Windows. Start it by double-clicking "Set up voice.cmd".
# Downloads about 2.2 GB, and about 1.6 GB more with an NVIDIA graphics card. Needs no administrator rights.
# Everything goes into one folder; delete that folder to remove it. An update of the mod keeps it.
param([string]$Target = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'EchoMimic'), [switch]$CpuOnly, [switch]$NoCheck)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = 'Tls12'
Add-Type -AssemblyName System.IO.Compression.FileSystem

try {
    if (-not [Environment]::Is64BitOperatingSystem) { throw 'A 64-bit Windows is needed.' }
    $card = $null
    if (-not $CpuOnly -and (Get-Command nvidia-smi -ErrorAction SilentlyContinue)) { $card = & nvidia-smi --query-gpu=name --format=csv,noheader | Select-Object -First 1 }
    New-Item -ItemType Directory -Force $Target | Out-Null
    $Target = (Resolve-Path $Target).Path
    $free = (New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($Target))).AvailableFreeSpace / 1GB
    Write-Host "EchoMimic voice setup. Folder: $Target"
    Write-Host $(if ($card) { "Graphics card: $card" } else { 'No NVIDIA graphics card: the voice will run on the processor.' })
    if ($free -lt 6 -and -not (Test-Path "$Target\ready.txt")) { throw ('Only {0:0.0} GB free on this drive. 6 GB are needed during the installation.' -f $free) }

    # uv installs Python and its libraries. This is a private copy; nothing else on the PC changes.
    $uv = "$Target\uv\uv.exe"
    if (-not (Test-Path $uv)) {
        Write-Host '1/3 Installer'
        $zip = "$Target\uv.zip"
        & curl.exe --fail --location --silent --show-error --output $zip 'https://github.com/astral-sh/uv/releases/download/0.14.0/uv-x86_64-pc-windows-msvc.zip'
        if ($LASTEXITCODE -ne 0) { throw 'Download failed: uv' }
        if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne '4599e5fcab7f4eb1c1524c2ead0a95f825971b5d32015cdc22477193b4b7e27f') { throw 'The downloaded uv is not the expected file.' }
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, "$Target\uv")
        Remove-Item $zip
    }
    $env:UV_CACHE_DIR = "$Target\cache"
    $env:UV_PYTHON_INSTALL_DIR = "$Target\python"
    $env:UV_PYTHON_PREFERENCE = 'only-managed'
    $env:UV_NO_CONFIG = '1'

    Write-Host '2/3 Python and libraries'
    & $uv venv --quiet --allow-existing --python 3.12 "$Target\voice-env"
    if ($LASTEXITCODE -ne 0) { throw 'Python could not be installed.' }
    $python = "$Target\voice-env\Scripts\python.exe"
    if ($card) {
        # faster-whisper asks for the CPU runtime, which would overwrite the graphics card version.
        & $uv pip install --quiet --python $python --override "$PSScriptRoot\no-cpu-runtime.txt" -r "$PSScriptRoot\requirements-gpu.txt"
    } else {
        & $uv pip install --quiet --python $python -r "$PSScriptRoot\requirements.txt"
    }
    if ($LASTEXITCODE -ne 0) { throw 'The libraries could not be installed.' }
    if (Test-Path "$Target\cache") { Remove-Item "$Target\cache" -Recurse -Force }

    function Get-Model([string]$Repo, [string]$Version, [string[]]$Files, [string]$Folder) {
        foreach ($file in $Files) {
            $path = Join-Path $Folder $file
            if (Test-Path $path) { continue }
            New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
            Write-Host "    $file"
            & curl.exe --fail --location --retry 3 --continue-at - --progress-bar --output "$path.part" "https://huggingface.co/$Repo/resolve/$Version/$file"
            if ($LASTEXITCODE -ne 0) { throw "Download failed: $file. Start the setup again, it goes on where it stopped." }
            Move-Item "$path.part" $path
        }
    }

    Write-Host '3/3 Voice model'
    Get-Model 'Masterx/chatterbox-multilingual-v3-ONNX' '19b94afe41de738624b2f3afc75b4cd56221fbeb' @('tokenizer.json', 'default_voice.wav',
        'onnx/speech_encoder.onnx', 'onnx/speech_encoder.onnx_data', 'onnx/embed_tokens.onnx', 'onnx/embed_tokens.onnx_data',
        'onnx/language_model_q4.onnx', 'onnx/language_model_q4.onnx_data', 'onnx/conditional_decoder.onnx', 'onnx/conditional_decoder.onnx_data') "$Target\models\chatterbox-v3"
    Get-Model 'Systran/faster-whisper-small' '536b0662742c02347bc0e980a01041f333bce120' @('config.json', 'model.bin', 'tokenizer.json', 'vocabulary.txt') "$Target\models\whisper-small"

    if (-not $NoCheck) {
        Write-Host 'Checking: the program makes two test lines. This can take a minute.'
        New-Item -ItemType Directory -Force "$Target\test" | Out-Null
        & $python -I "$PSScriptRoot\check.py" "$Target\models" "$Target\models\chatterbox-v3\default_voice.wav" "$Target\test"
        if ($LASTEXITCODE -ne 0) { throw 'The voice program does not work on this PC.' }
    }
    Set-Content "$Target\ready.txt" 'installed'
    Write-Host ''
    Write-Host 'Done. You can host with EchoMimic now.' -ForegroundColor Green
} catch {
    Write-Host ''
    Write-Host "Not finished: $_" -ForegroundColor Red
    exit 1
}
