# Build the MSI from the same files distributed in the portable archive.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $PSScriptRoot
& (Join-Path $root 'build.ps1') -Package
$info = (Get-Item -LiteralPath (Join-Path $root 'MoqiWriter.exe')).VersionInfo
$version = '{0}.{1}.{2}' -f $info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart
$work = Join-Path $root "dist\v$version"
$assets = Join-Path $work 'assets'
$tools = Join-Path $work 'wixtools'
$payload = Join-Path $work 'payload'
$wixZip = Join-Path $work 'wix314-binaries.zip'
$prefix = "MoqiWriter-$version"
$zip = Join-Path $assets "$prefix-Windows-x64.zip"
$msi = Join-Path $assets "$prefix-Setup-x64.msi"
New-Item -ItemType Directory -Force -Path $assets | Out-Null
if (!(Test-Path -LiteralPath $wixZip)) {
    $url = 'https://github.com/wixtoolset/wix3/releases/download/wix3141rtm/wix314-binaries.zip'
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $wixZip -TimeoutSec 180
}
if ((Get-FileHash -LiteralPath $wixZip -Algorithm SHA256).Hash -ne '6AC824E1642D6F7277D0ED7EA09411A508F6116BA6FAE0AA5F2C7DAA2FF43D31') {
    throw 'Unexpected WiX 3.14.1 tools archive hash.'
}
Expand-Archive -LiteralPath $wixZip -DestinationPath $tools -Force
Copy-Item -LiteralPath (Join-Path $root 'MoqiWriter-Windows-x64.zip') -Destination $zip -Force
Expand-Archive -LiteralPath $zip -DestinationPath $payload -Force
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $names = $archive.Entries | ForEach-Object { $_.FullName.Replace('\','/') }
    $lines = @('<Include>')
    $index = 0
    foreach ($name in ($names | Sort-Object)) {
        if ($name -match '^PDFium-Licenses/([A-Za-z0-9_.-]+)$') {
            $index++
            $lines += ('  <File Id="Notice{0}" Source="$(var.Payload)\PDFium-Licenses\{1}"/>' -f $index,$Matches[1])
        } elseif ($name -notin 'MoqiWriter.exe','README.md','pdfium.dll','Spelling-License.txt','docs/home.png','docs/','PDFium-Licenses/') {
            throw "Unexpected portable file: $name"
        }
    }
    if (!$index) { throw 'No PDFium license notices found.' }
    $lines += '</Include>'
    Set-Content -LiteralPath (Join-Path $work 'Notices.wxi') -Encoding UTF8 -Value $lines
}
finally { $archive.Dispose() }
$obj = Join-Path $work 'MoqiWriter.wixobj'
& (Join-Path $tools 'candle.exe') -nologo -arch x64 "-dVersion=$version" "-dSource=$root" "-dPayload=$payload" "-I$work" -out $obj (Join-Path $PSScriptRoot 'MoqiWriter.wxs')
if ($LASTEXITCODE) { throw 'WiX compilation failed.' }
# ICE91 warns about per-user locations for machine-wide installs. This MSI is per-user only.
& (Join-Path $tools 'light.exe') -nologo '-sice:ICE91' -ext (Join-Path $tools 'WixUIExtension.dll') -ext (Join-Path $tools 'WixNetFxExtension.dll') '-cultures:zh-cn' -spdb -out $msi $obj
if ($LASTEXITCODE) { throw 'WiX linking failed.' }
$hashes = foreach ($file in $msi, $zip) {
    '{0}  {1}' -f (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant(), [IO.Path]::GetFileName($file)
}
Set-Content -LiteralPath (Join-Path $assets 'SHA256SUMS.txt') -Value $hashes -Encoding ASCII
Get-ChildItem -LiteralPath $assets | Select-Object Name,Length
