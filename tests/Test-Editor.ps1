param([string]$Program = (Join-Path $PSScriptRoot '..\MoqiWriter.exe'), [switch]$CheckPdf)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$folder = Join-Path ([IO.Path]::GetTempPath()) ('MoqiTest-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $folder | Out-Null
$test = Join-Path $folder 'EditorCheck.exe'
$document = Join-Path $folder 'check.docx'
try {
    & "$framework\csc.exe" /nologo /target:exe /platform:x64 /codepage:65001 "/out:$test" "/r:$framework\WPF\WindowsBase.dll" "/r:$framework\WPF\PresentationCore.dll" "/r:$framework\WPF\PresentationFramework.dll" /r:System.Xaml.dll /r:System.Xml.Linq.dll /r:System.IO.Compression.dll (Join-Path $PSScriptRoot 'EditorCheck.cs')
    if ($LASTEXITCODE) { throw 'Test compilation failed.' }
    & $test (Resolve-Path -LiteralPath $Program).Path $document 'crash'
    if ($LASTEXITCODE) { throw 'Recovery fixture failed.' }
    $mode = if ($CheckPdf) { 'pdf' } else { 'editor' }
    & $test (Resolve-Path -LiteralPath $Program).Path $document $mode
    if ($LASTEXITCODE) { throw 'Editor checks failed.' }
}
finally {
    foreach ($file in $document, $test, (Join-Path $folder 'personal.docx'), ([IO.Path]::ChangeExtension($document, '.pdf')), ([IO.Path]::ChangeExtension($document, '.copy.docx'))) {
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
    }
    if (-not (Get-ChildItem -LiteralPath $folder -Force)) { Remove-Item -LiteralPath $folder }
}
