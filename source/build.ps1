param([string]$dest='Pro2Link-2.4.0.exe', [switch]$Test)
$ErrorActionPreference='Stop'

    $fw="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
    $refs=@('Foundation','Devices','Storage','System') | ForEach-Object {"/reference:$env:windir\System32\WinMetadata\Windows.$_.winmd"}
    $options=@('/target:winexe','Pro2Link.cs','Wireless.cs','Tuning.cs','Studio.cs','Engine.cs','Services.cs','Hub.cs','ControlPlus.cs','Personal.cs','Health.cs','Exam.cs','LinkHistory.cs','Library.cs','Effects.cs','Lang.cs')
    if ($Test) {
        $dest=Join-Path ([IO.Path]::GetTempPath()) ("Pro2Link-specs-"+[guid]::NewGuid().ToString('N')+".exe")
        $options=@('/target:exe','/main:Specs','Pro2Link.cs','Wireless.cs','Tuning.cs','Studio.cs','Engine.cs','Services.cs','Hub.cs','ControlPlus.cs','Personal.cs','Health.cs','Exam.cs','LinkHistory.cs','Library.cs','Effects.cs','Lang.cs','specs.cs')
    }
    $options = foreach ($arg in $options) { if ($arg.EndsWith('.cs')) { Join-Path $PSScriptRoot $arg } else { $arg } }
    if (-not [IO.Path]::IsPathRooted($dest)) { $dest=Join-Path $PSScriptRoot $dest }
    & "$fw\csc.exe" /nologo /utf8output /codepage:65001 /optimize+ /platform:x64 /out:$dest /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/reference:$fw\System.Runtime.WindowsRuntime.dll" "/reference:$fw\System.Runtime.dll" "/reference:$fw\System.Runtime.InteropServices.WindowsRuntime.dll" @refs @options
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed' }
    if ($Test) {
        try {
            & $dest
            if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
        } finally { Remove-Item -LiteralPath $dest }
    }

