param([string]$dest='Pro2Link-1.6.0.exe', [switch]$Test)
$ErrorActionPreference='Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $fw="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
    $refs=@('Foundation','Devices','Storage','System') | ForEach-Object {"/reference:$env:windir\System32\WinMetadata\Windows.$_.winmd"}
    $options=@('/target:winexe','Pro2Link.cs')
    if ($Test) {
        $dest=Join-Path ([IO.Path]::GetTempPath()) ("Pro2Link-specs-"+[guid]::NewGuid().ToString('N')+".exe")
        $options=@('/target:exe','/main:Specs','Pro2Link.cs','specs.cs')
    }
    & "$fw\csc.exe" /nologo /codepage:65001 /optimize+ /platform:x64 /out:$dest /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/reference:$fw\System.Runtime.WindowsRuntime.dll" "/reference:$fw\System.Runtime.dll" "/reference:$fw\System.Runtime.InteropServices.WindowsRuntime.dll" @refs @options
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed' }
    if ($Test) {
        try {
            & $dest
            if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
        } finally { Remove-Item -LiteralPath $dest }
    }
} finally { Pop-Location }
