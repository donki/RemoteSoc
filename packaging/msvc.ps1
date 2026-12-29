# Lo común a los dos componentes en C++: encontrar el compilador y sus datos de versión.

# vcvars64.bat del Visual Studio o BuildTools que haya, sea cual sea su año.
function Get-VcVars {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
    $roots = if (Test-Path $vswhere) { & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath }
    $vcvars = @($roots) + "${env:ProgramFiles(x86)}\Microsoft Visual Studio\2022\BuildTools" |
        Where-Object { $_ } | ForEach-Object { Join-Path $_ "VC\Auxiliary\Build\vcvars64.bat" } | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $vcvars) { throw "No se encontró vcvars64.bat (Visual Studio o BuildTools con C++)." }
    $vcvars
}

# Escribe el .rc con el producto y la versión de AppVersion.cs, los mismos que llevan los ejecutables de .NET.
function New-VersionResource([string]$Path, [string]$FileName, [string]$Description) {
    $cs = [IO.File]::ReadAllText((Join-Path (Split-Path -Parent $PSScriptRoot) "src\RemoteSoc.Protocol\AppVersion.cs"))
    if ($cs -notmatch 'Current\s*=\s*"([^"]+)"') { throw "No se pudo leer AppVersion.Current." }
    $version = $Matches[1]; $commas = $version -replace '\.', ','
    [IO.File]::WriteAllText($Path, @"
1 VERSIONINFO
FILEVERSION $commas
PRODUCTVERSION $commas
BEGIN
  BLOCK "StringFileInfo"
  BEGIN
    BLOCK "040904B0"
    BEGIN
      VALUE "CompanyName", "sOCratic"
      VALUE "FileDescription", "$Description"
      VALUE "FileVersion", "$version"
      VALUE "LegalCopyright", "Copyright (c) 2026 donki. MIT License"
      VALUE "OriginalFilename", "$FileName"
      VALUE "ProductName", "RemoteSoc"
      VALUE "ProductVersion", "$version"
    END
  END
  BLOCK "VarFileInfo"
  BEGIN
    VALUE "Translation", 0x409, 1200
  END
END
"@)
}
