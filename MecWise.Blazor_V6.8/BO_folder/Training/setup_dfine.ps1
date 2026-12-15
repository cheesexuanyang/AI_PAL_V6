<#
  D-FINE M on the GPU VM (phase 2 of several models per run, 7 Dec 2026). Run once, over Remote Desktop, in PowerShell:

      powershell -ExecutionPolicy Bypass -File C:\train\setup_dfine.ps1

  It makes D-FINE's own Python (C:\train\venv_dfine) next to RF-DETR's (C:\train\venv, not touched), puts D-FINE's code
  at a fixed version in C:\train\dfine\code and D-FINE M's COCO weights in C:\train\dfine\weights, then runs D-FINE's own
  check. Safe to run again: it checks what is there and replaces only what is missing or different.

  Needs next to it in C:\train: train_dfine.py, train_rfdetr.py, requirements-dfine.txt. Internet (pypi.org,
  download.pytorch.org, github.com), about 6 GB free on C:, about 10-15 minutes. Nothing is sent to the cloud.
#>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'        # Windows PowerShell's progress bar makes downloads very slow
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$train      = 'C:\train'
$venv       = Join-Path $train 'venv_dfine'
$py         = Join-Path $venv 'Scripts\python.exe'
$dfine      = Join-Path $train 'dfine'
$code       = Join-Path $dfine 'code'
$commit     = '956d1709314c2c6a4df6f34de232054578a7449f'      # D-FINE's code as tested on 7 Dec 2026
$weightsUrl = 'https://github.com/Peterande/storage/releases/download/dfinev1.0/dfine_m_coco.pth'
$weightsSha = 'B44A7586BF490858C7B8BCE9E44BD025CB88724DF9A07A8DEB3AE1C12E608195'

function Step([string]$text) { Write-Host ''; Write-Host "== $text" -ForegroundColor Cyan }

foreach ($f in 'train_dfine.py', 'train_rfdetr.py', 'requirements-dfine.txt') {
    if (-not (Test-Path (Join-Path $train $f))) { throw "Copy $f to $train first (it is in BO_folder\Training)." }
}

# 1. D-FINE's own Python, from the same Python as RF-DETR's venv (3.14)
Step "1 of 4: D-FINE's own Python ($venv)"
if (-not (Test-Path $py)) {
    $basePython = $null
    $cfgFile = Join-Path $train 'venv\pyvenv.cfg'
    if (Test-Path $cfgFile) {
        $pyHome = (Get-Content $cfgFile | Where-Object { $_ -match '^\s*home\s*=' } | Select-Object -First 1) -replace '^\s*home\s*=\s*', ''
        if ($pyHome -and (Test-Path (Join-Path $pyHome.Trim() 'python.exe'))) { $basePython = Join-Path $pyHome.Trim() 'python.exe' }
    }
    if (-not $basePython) { $basePython = (& py -3.14 -c "import sys; print(sys.executable)").Trim() }
    Write-Host "making it from $basePython"
    & $basePython -m venv $venv
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $py)) { throw "Could not make $venv." }
}
Write-Host 'installing the packages (torch with CUDA is about 2.5 GB to download; it takes a while)'
& $py -m pip install --disable-pip-version-check -r (Join-Path $train 'requirements-dfine.txt')
if ($LASTEXITCODE -ne 0) { throw "pip could not install D-FINE's packages (see the lines above)." }
& $py -c "import torch; print('torch', torch.__version__, '- GPU found:', torch.cuda.is_available())"

# 2. D-FINE's code, at the version tested
Step "2 of 4: D-FINE's code ($code)"
$commitFile = Join-Path $code 'MECWISE_COMMIT.txt'
$have = if (Test-Path $commitFile) { (Get-Content $commitFile -Raw).Trim() } else { '' }
if ($have -eq $commit) {
    Write-Host "already there ($($commit.Substring(0, 12)))"
} else {
    New-Item -ItemType Directory -Force $dfine | Out-Null
    $zip = Join-Path $dfine "D-FINE-$commit.zip"
    $unzip = Join-Path $dfine 'unzip'
    Invoke-WebRequest -UseBasicParsing -Uri "https://codeload.github.com/Peterande/D-FINE/zip/$commit" -OutFile $zip
    if (Test-Path $unzip) { Remove-Item -Recurse -Force $unzip }
    Expand-Archive -Path $zip -DestinationPath $unzip -Force
    if (Test-Path $code) { Remove-Item -Recurse -Force $code }
    Move-Item (Join-Path $unzip "D-FINE-$commit") $code
    Remove-Item -Recurse -Force $unzip
    Remove-Item -Force $zip
    Set-Content -Encoding ascii -Path $commitFile -Value $commit
    Write-Host "put in place ($($commit.Substring(0, 12)))"
}

# 3. D-FINE M's COCO weights (not the Objects365 ones: their makers say those may not be cleared for commercial use)
Step "3 of 4: D-FINE M's COCO weights"
$weightsDir = Join-Path $dfine 'weights'
New-Item -ItemType Directory -Force $weightsDir | Out-Null
$weights = Join-Path $weightsDir 'dfine_m_coco.pth'
if ((Test-Path $weights) -and (Get-FileHash $weights -Algorithm SHA256).Hash -eq $weightsSha) {
    Write-Host 'already there'
} else {
    Invoke-WebRequest -UseBasicParsing -Uri $weightsUrl -OutFile $weights
    $got = (Get-FileHash $weights -Algorithm SHA256).Hash
    if ($got -ne $weightsSha) { Remove-Item -Force $weights; throw "The weights file is not the expected one (SHA-256 $got)." }
    Write-Host ('downloaded ({0:N0} MB, checked)' -f ((Get-Item $weights).Length / 1MB))
}

# 4. D-FINE's own check: it loads, takes the weights and runs one tile
Step "4 of 4: D-FINE's check"
& $py (Join-Path $train 'train_dfine.py') --self-check
if ($LASTEXITCODE -ne 0) { throw "D-FINE's check failed (see the line above)." }

Write-Host ''
Write-Host 'Set up. Next, the 1-epoch test on the GPU (about 5-10 minutes; it reads PADDY v11 from the cloud, sends nothing).' -ForegroundColor Green
Write-Host 'First check nothing else holds the GPU: nvidia-smi (and ollama ps). Then:'
Write-Host "  $py C:\train\train_dfine.py --use-case PADDY --version 11 --smoke 100000"
