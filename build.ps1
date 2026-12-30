param([switch]$Package)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Restore-Pdfium.ps1')
$framework = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$metadata = Join-Path $env:windir 'System32\WinMetadata'
$output = Join-Path $PSScriptRoot 'MoqiWriter.exe'
$references = @(
    "$framework\WPF\WindowsBase.dll"
    "$framework\WPF\PresentationCore.dll"
    "$framework\WPF\PresentationFramework.dll"
    "$framework\WPF\System.Printing.dll"
    "$framework\WPF\ReachFramework.dll"
    "$framework\System.IO.Compression.dll"
    'System.Xml.Linq.dll'
    'System.Xaml.dll'
    'Microsoft.CSharp.dll'
    "$metadata\Windows.Foundation.winmd"
    "$metadata\Windows.Globalization.winmd"
    "$metadata\Windows.Graphics.winmd"
    "$metadata\Windows.Media.winmd"
    "$metadata\Windows.Storage.winmd"
)
foreach ($name in 'System.Runtime','System.Runtime.WindowsRuntime','System.Runtime.InteropServices.WindowsRuntime') {
    $references += Get-ChildItem "$env:windir\Microsoft.NET\assembly\GAC_MSIL\$name" -Recurse -Filter "$name.dll" |
        Select-Object -First 1 -ExpandProperty FullName
}
$arguments = @(
    '/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001',
    "/out:$output", "/win32manifest:$PSScriptRoot\app.manifest", "/win32icon:$PSScriptRoot\reader.ico",
    "/resource:$PSScriptRoot\Reader.xaml,Reader.xaml"
    "/resource:$PSScriptRoot\PagePreview.xaml,PagePreview.xaml"
    "/resource:$PSScriptRoot\english.txt.gz,english.txt.gz"
    "/resource:$PSScriptRoot\Spelling-License.txt,Spelling-License.txt"
)
$arguments += $references | ForEach-Object { "/reference:$_" }
$arguments += Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' | Select-Object -ExpandProperty FullName
& "$framework\csc.exe" $arguments
if ($LASTEXITCODE -ne 0) { throw "Build failed (exit code $LASTEXITCODE)." }
Write-Output $output
if ($Package) {
    $release = Join-Path $PSScriptRoot 'MoqiWriter-Windows-x64.zip'
    $files = 'MoqiWriter.exe','pdfium.dll','README.md','Spelling-License.txt','PDFium-Licenses','docs' |
        ForEach-Object { Join-Path $PSScriptRoot $_ }
    Compress-Archive -LiteralPath $files -DestinationPath $release -CompressionLevel Optimal -Force
    Write-Output $release
}
