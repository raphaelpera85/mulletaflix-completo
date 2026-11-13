$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot '..\Assert-StageIntegrity.ps1')

$pythonInstaller = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\..\install-python-if-missing.ps1') -Raw
if ($pythonInstaller -notmatch 'MULLETAFLIX_DATA_PATH' -or
    $pythonInstaller -notmatch 'MulletaFlix\\Server\\data' -or
    $pythonInstaller -notmatch 'Join-Path \$dataDirectory .+Tools\\NebulaPython') {
    throw 'Nebula Python runtime must be installed under the writable server data directory.'
}
if ($pythonInstaller -notmatch 'ProgramFiles.*Python314\\python\.exe' -or
    $pythonInstaller -notmatch 'C:\\Python314\\python\.exe' -or
    $pythonInstaller -notmatch 'python/3\.14\.10/python-3\.14\.10-amd64\.exe' -or
    $pythonInstaller -match 'python-3\.13\.7-amd64\.exe') {
    throw 'Nebula installer must prefer the supported Python 3.14 runtime and avoid the obsolete 3.13.7 fallback.'
}
$stageBuilder = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\..\build-stage-and-installer.ps1') -Raw
if ($stageBuilder -notmatch "'logging_safety\.py'") {
    throw 'Windows stage builder must copy the shared Nebula logging safety module.'
}

$fixtureRoot = Join-Path ([System.IO.Path]::GetTempPath()) "mflx-stage-integrity-$([guid]::NewGuid().ToString('N'))"
$stageDirectory = Join-Path $fixtureRoot 'stage'
$projectRoot = $fixtureRoot
$sourceDownloader = Join-Path $projectRoot 'MulletaFlix-master\Tools\NebulaPython\tools\strm_downloader.py'
$stagedDownloader = Join-Path $stageDirectory 'Tools\NebulaPython\tools\strm_downloader.py'
$publishDirectory = Join-Path $fixtureRoot 'candidate-publish'
$requiredFiles = @(
    'MulletaFlix.exe',
    'MulletaFlix.dll',
    'MulletaFlix.Server.Implementations.dll',
    'MulletaFlix-web\index.html',
    'MulletaFlix-web\serviceworker.js',
    'Tools\mount_drive_n.py',
    'Tools\NebulaPython\main.py',
    'Tools\NebulaPython\stream_service.py',
    'Tools\NebulaPython\generate_strm.py',
    'Tools\NebulaPython\upload_checkpoint.py',
    'Tools\NebulaPython\ftp\pathio.py',
    'Tools\NebulaPython\tools\logging_safety.py',
    'Tools\NebulaPython\tools\mongo_admission.py',
    'Tools\NebulaPython\requirements.in',
    'Tools\NebulaPython\requirements.txt',
    'Tools\NebulaPython\requirements.lock',
    'install-rclone-if-missing.ps1',
    'nssm.exe',
    'mulletaflix-windows-tray\MulletaFlix.Windows.Tray.exe'
)

try {
    foreach ($relativePath in $requiredFiles) {
        $path = Join-Path $stageDirectory $relativePath
        [void][System.IO.Directory]::CreateDirectory((Split-Path -Parent $path))
        [System.IO.File]::WriteAllText($path, 'fixture')
    }
    $webAssets = Join-Path $stageDirectory 'MulletaFlix-web\assets'
    [void][System.IO.Directory]::CreateDirectory($webAssets)
    [System.IO.File]::WriteAllText((Join-Path $stageDirectory 'MulletaFlix-web\index.html'), '<script src="./assets/app.js"></script>')
    [System.IO.File]::WriteAllText((Join-Path $webAssets 'app.js'), 'fixture')
    [void][System.IO.Directory]::CreateDirectory((Split-Path -Parent $sourceDownloader))
    [void][System.IO.Directory]::CreateDirectory((Split-Path -Parent $stagedDownloader))
    $validDownloader = 'logger.info("[STRM-WORKER-MONGO-READY]")'
    [System.IO.File]::WriteAllText($sourceDownloader, $validDownloader)
    [System.IO.File]::WriteAllText($stagedDownloader, $validDownloader)
    $sourceAdmission = Join-Path $projectRoot 'MulletaFlix-master\Tools\NebulaPython\tools\mongo_admission.py'
    $stagedAdmission = Join-Path $stageDirectory 'Tools\NebulaPython\tools\mongo_admission.py'
    [void][System.IO.Directory]::CreateDirectory((Split-Path -Parent $sourceAdmission))
    [void][System.IO.Directory]::CreateDirectory((Split-Path -Parent $stagedAdmission))
    [System.IO.File]::WriteAllText($sourceAdmission, 'current-admission')
    [System.IO.File]::WriteAllText($stagedAdmission, 'current-admission')
    $sourceCheckpoint = Join-Path $projectRoot 'MulletaFlix-master\Tools\NebulaPython\upload_checkpoint.py'
    $stagedCheckpoint = Join-Path $stageDirectory 'Tools\NebulaPython\upload_checkpoint.py'
    [void][System.IO.Directory]::CreateDirectory((Split-Path -Parent $sourceCheckpoint))
    [void][System.IO.Directory]::CreateDirectory((Split-Path -Parent $stagedCheckpoint))
    [System.IO.File]::WriteAllText($sourceCheckpoint, 'current-upload-checkpoint')
    [System.IO.File]::WriteAllText($stagedCheckpoint, 'current-upload-checkpoint')
    $sourceRequirementsLock = Join-Path $projectRoot 'MulletaFlix-master\Tools\NebulaPython\requirements.lock'
    [void][System.IO.Directory]::CreateDirectory((Split-Path -Parent $sourceRequirementsLock))
    [System.IO.File]::WriteAllText($sourceRequirementsLock, 'locked dependency fixture')
    [System.IO.File]::WriteAllText((Join-Path $stageDirectory 'Tools\NebulaPython\requirements.lock'), 'locked dependency fixture')
    [void][System.IO.Directory]::CreateDirectory($publishDirectory)
    [void][System.IO.Directory]::CreateDirectory((Join-Path $projectRoot '.build\server-publish'))
    foreach ($assemblyName in @('MediaBrowser.Model.dll', 'MulletaFlix.Server.Implementations.dll', 'MulletaFlix.dll')) {
        [System.IO.File]::WriteAllText((Join-Path $publishDirectory $assemblyName), 'candidate-publish')
        [System.IO.File]::WriteAllText((Join-Path $stageDirectory $assemblyName), 'candidate-publish')
        [System.IO.File]::WriteAllText((Join-Path (Join-Path $projectRoot '.build\server-publish') $assemblyName), 'stale-default-publish')
    }

    Assert-StageIntegrity -StageDirectory $stageDirectory -ProjectRoot $projectRoot -PublishDirectory $publishDirectory

    [System.IO.File]::WriteAllText($stagedDownloader, 'stale-stage-copy')
    $mismatchRejected = $false
    try {
        Assert-StageIntegrity -StageDirectory $stageDirectory -ProjectRoot $projectRoot -PublishDirectory $publishDirectory
    } catch {
        $mismatchRejected = $_.Exception.Message -like '*downloader differs from the current server source*'
        if (-not $mismatchRejected) { throw }
    }
    if (-not $mismatchRejected) {
        throw 'Stage integrity accepted a stale Nebula STRM downloader.'
    }
    [System.IO.File]::WriteAllText($stagedDownloader, $validDownloader)

    $invalidDownloader = 'logger.info("[STRM-WORKER-READY]")'
    [System.IO.File]::WriteAllText($sourceDownloader, $invalidDownloader)
    [System.IO.File]::WriteAllText($stagedDownloader, $invalidDownloader)
    $missingReadinessContractRejected = $false
    try {
        Assert-StageIntegrity -StageDirectory $stageDirectory -ProjectRoot $projectRoot -PublishDirectory $publishDirectory
    } catch {
        $missingReadinessContractRejected = $_.Exception.Message -like '*Mongo readiness contract*'
        if (-not $missingReadinessContractRejected) { throw }
    }
    if (-not $missingReadinessContractRejected) {
        throw 'Stage integrity accepted a downloader without the Mongo readiness contract.'
    }
    [System.IO.File]::WriteAllText($sourceDownloader, $validDownloader)
    [System.IO.File]::WriteAllText($stagedDownloader, $validDownloader)

    $stagedRequirementsLock = Join-Path $stageDirectory 'Tools\NebulaPython\requirements.lock'
    [System.IO.File]::WriteAllText($stagedRequirementsLock, 'stale dependency lock')
    $lockMismatchRejected = $false
    try {
        Assert-StageIntegrity -StageDirectory $stageDirectory -ProjectRoot $projectRoot -PublishDirectory $publishDirectory
    } catch {
        $lockMismatchRejected = $_.Exception.Message -like '*dependency lock differs*'
        if (-not $lockMismatchRejected) { throw }
    }
    if (-not $lockMismatchRejected) {
        throw 'Stage integrity accepted a stale Nebula dependency lock.'
    }
    [System.IO.File]::WriteAllText($stagedRequirementsLock, 'locked dependency fixture')

    $stagedGenerator = Join-Path $stageDirectory 'Tools\NebulaPython\generate_strm.py'
    [System.IO.File]::Delete($stagedGenerator)
    $missingGeneratorRejected = $false
    try {
        Assert-StageIntegrity -StageDirectory $stageDirectory -ProjectRoot $projectRoot -PublishDirectory $publishDirectory
    } catch {
        $missingGeneratorRejected = $_.Exception.Message -like '*generate_strm.py*'
        if (-not $missingGeneratorRejected) { throw }
    }
    if (-not $missingGeneratorRejected) {
        throw 'Stage integrity accepted a Python worker package missing generate_strm.py.'
    }
    [System.IO.File]::WriteAllText($stagedGenerator, 'current-generator')

    $stagedCheckpoint = Join-Path $stageDirectory 'Tools\NebulaPython\upload_checkpoint.py'
    [System.IO.File]::Delete($stagedCheckpoint)
    $missingCheckpointRejected = $false
    try {
        Assert-StageIntegrity -StageDirectory $stageDirectory -ProjectRoot $projectRoot -PublishDirectory $publishDirectory
    } catch {
        $missingCheckpointRejected = $_.Exception.Message -like '*upload_checkpoint.py*'
        if (-not $missingCheckpointRejected) { throw }
    }
    if (-not $missingCheckpointRejected) {
        throw 'Stage integrity accepted a Python worker package missing upload_checkpoint.py.'
    }
    [System.IO.File]::WriteAllText($stagedCheckpoint, 'current-upload-checkpoint')

    [System.IO.File]::WriteAllText($stagedCheckpoint, 'stale-upload-checkpoint')
    $checkpointMismatchRejected = $false
    try {
        Assert-StageIntegrity -StageDirectory $stageDirectory -ProjectRoot $projectRoot -PublishDirectory $publishDirectory
    } catch {
        $checkpointMismatchRejected = $_.Exception.Message -like '*upload checkpoint differs*'
        if (-not $checkpointMismatchRejected) { throw }
    }
    if (-not $checkpointMismatchRejected) {
        throw 'Stage integrity accepted a stale Nebula upload checkpoint.'
    }
    [System.IO.File]::WriteAllText($stagedCheckpoint, 'current-upload-checkpoint')

    [System.IO.File]::Delete($stagedAdmission)
    $missingAdmissionRejected = $false
    try {
        Assert-StageIntegrity -StageDirectory $stageDirectory -ProjectRoot $projectRoot -PublishDirectory $publishDirectory
    } catch {
        $missingAdmissionRejected = $_.Exception.Message -like '*mongo_admission.py*'
        if (-not $missingAdmissionRejected) { throw }
    }
    if (-not $missingAdmissionRejected) {
        throw 'Stage integrity accepted a Python worker package missing mongo_admission.py.'
    }

    $stagedLoggingSafety = Join-Path $stageDirectory 'Tools\NebulaPython\tools\logging_safety.py'
    [System.IO.File]::Delete($stagedLoggingSafety)
    $missingLoggingSafetyRejected = $false
    try {
        Assert-StageIntegrity -StageDirectory $stageDirectory -ProjectRoot $projectRoot -PublishDirectory $publishDirectory
    } catch {
        $missingLoggingSafetyRejected = $_.Exception.Message -like '*logging_safety.py*'
        if (-not $missingLoggingSafetyRejected) { throw }
    }
    if (-not $missingLoggingSafetyRejected) {
        throw 'Stage integrity accepted a Python worker package missing logging_safety.py.'
    }

    Write-Host 'Stage integrity accepted matching Nebula modules and dependency lock, and rejected stale downloader or lock, missing readiness contract, generator, admission, or logging safety module.'
}
finally {
    if ([System.IO.Directory]::Exists($fixtureRoot)) {
        [System.IO.Directory]::Delete($fixtureRoot, $true)
    }
}
