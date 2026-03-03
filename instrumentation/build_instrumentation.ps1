param(
    [Parameter(Mandatory = $true)]
    [string]$DetoursRoot,
    [ValidateSet("x64", "x86")]
    [string]$Arch = "x64",
    [string]$OutDir = (Join-Path $PSScriptRoot "bin")
)

$source = Join-Path $PSScriptRoot "native\\com_map_instrument.cpp"
if (-not (Test-Path $source)) {
    throw "Missing source file: $source"
}

$includeDir = Join-Path $DetoursRoot "include"
if (-not (Test-Path $includeDir)) {
    throw "Detours include dir not found: $includeDir"
}

$libDir = if ($Arch -eq "x64") {
    Join-Path $DetoursRoot "lib.X64"
} else {
    Join-Path $DetoursRoot "lib.X86"
}

if (-not (Test-Path $libDir)) {
    throw "Detours lib dir not found: $libDir"
}

$outArchDir = Join-Path $OutDir $Arch
New-Item -ItemType Directory -Force -Path $outArchDir | Out-Null

$outDll = Join-Path $outArchDir ("com_map_instrument_{0}.dll" -f $Arch)

Write-Host "Building $Arch hook DLL..."
& cl /nologo /EHsc /W3 /DUNICODE /D_UNICODE /LD `
    /I "$includeDir" `
    "$source" `
    /link /OUT:"$outDll" /LIBPATH:"$libDir" detours.lib rpcrt4.lib

if ($LASTEXITCODE -ne 0) {
    throw "Build failed (exit $LASTEXITCODE)."
}

Write-Host "Built: $outDll"
