$ErrorActionPreference = 'Stop'
$runtime = Join-Path $PSScriptRoot 'pdfium.dll'
$runtimeHash = 'FB898A1F5ACE57805834F390407500BDB6EF93EFF326A252AD334A8AAE809D8E'
if (Test-Path -LiteralPath $runtime) {
    if ((Get-FileHash -LiteralPath $runtime -Algorithm SHA256).Hash -ne $runtimeHash) {
        throw 'Unexpected pdfium.dll. Move it aside before restoring the pinned Windows x64 runtime.'
    }
    return
}

# Extract only the native library. Python and pip are not required.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$url = 'https://files.pythonhosted.org/packages/5d/99/a37b6b902457569468ed5908c94e56cb6c4032541f02cf89f723d42a9148/pypdfium2-5.13.0-py3-none-win_amd64.whl'
$wheelHash = '47dcca2a8d507b5fd24f94c3c9d48fb379430f097bc20f01beff6c963ffbcedb'
$wheel = [IO.Path]::GetTempFileName()
$staged = Join-Path $PSScriptRoot ([guid]::NewGuid().ToString('N') + '.tmp')
try {
    Write-Host 'Restoring PDFium for Windows x64 from PyPI...'
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $wheel -TimeoutSec 90
    if ((Get-FileHash -LiteralPath $wheel -Algorithm SHA256).Hash -ne $wheelHash) {
        throw 'Unexpected pypdfium2 archive hash.'
    }
    $archive = [IO.Compression.ZipFile]::OpenRead($wheel)
    try {
        $entry = $archive.GetEntry('pypdfium2_raw/pdfium.dll')
        if (!$entry) { throw 'The Windows PDFium library is missing from the archive.' }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $staged)
    }
    finally { $archive.Dispose() }
    if ((Get-FileHash -LiteralPath $staged -Algorithm SHA256).Hash -ne $runtimeHash) {
        throw 'Unexpected PDFium library hash.'
    }
    [IO.File]::Move($staged, $runtime)
}
finally {
    [IO.File]::Delete($wheel)
    [IO.File]::Delete($staged)
}
