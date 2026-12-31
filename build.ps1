param(
    [string]$Configuration = 'Release',
    [string]$GameRoot = 'C:\Program Files (x86)\Steam\steamapps\common\People Playground',
    [switch]$EnableSteamBypass,
    [switch]$SkipVersionDeploy,
    [switch]$DeployVersions,
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'
if ($EnableSteamBypass -and $Configuration -ne 'Debug') {
    throw 'EnableSteamBypass is debug-only; use -Configuration Debug as well.'
}
$steamBypassProperty = 'EnableSteamBypass=' + $(if ($EnableSteamBypass) { 'true' } else { 'false' })
$sourceRoot = (Resolve-Path -LiteralPath $PSScriptRoot).Path
$publishVersions = $DeployVersions -and -not $SkipVersionDeploy
$dist = Join-Path $sourceRoot 'dist\ppgModCompiler'
if (-not (Test-Path -LiteralPath (Join-Path $GameRoot 'People Playground.exe'))) {
    throw "GameRoot does not contain People Playground.exe: $GameRoot"
}
$GameRoot = (Get-Item -LiteralPath $GameRoot).FullName
$env:GameRoot = $GameRoot

$dotnet = Get-Command dotnet.exe -ErrorAction SilentlyContinue
if (-not $dotnet) {
    throw 'The .NET 10 SDK is required to build. Install it from https://dotnet.microsoft.com/download/dotnet/10.0 and reopen the terminal.'
}
$sdkLines = @(& $dotnet.Source --list-sdks)
if ($LASTEXITCODE -ne 0 -or -not ($sdkLines | Where-Object { $_ -match '^10\.' })) {
    throw "The .NET 10 SDK is required. Installed SDKs: $($sdkLines -join ', ')"
}

$iscc = $null
if (-not $SkipInstaller) {
    $iscc = Join-Path $sourceRoot 'tools\InnoSetup7\ISCC.exe'
    if (-not (Test-Path -LiteralPath $iscc)) {
        $iscc = @(
            (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 7\ISCC.exe'),
            (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe')
        ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
    }
    if (-not $iscc) {
        $onPath = Get-Command ISCC.exe -ErrorAction SilentlyContinue
        $iscc = if ($onPath) { $onPath.Source } else { $null }
    }
    if (-not $iscc) {
        throw 'Inno Setup 7 was not found (tools\InnoSetup7 or installed). Install Inno Setup 7 from https://jrsoftware.org/isdl.php, or rerun with -SkipInstaller to build only the application payload.'
    }
}

Write-Host 'Publishing the compiler service...'
if (Test-Path -LiteralPath $dist) { Remove-Item -LiteralPath $dist -Recurse -Force }
dotnet publish (Join-Path $sourceRoot 'src\PPGModCompiler\PPGModCompiler.csproj') -c $Configuration -o $dist -p:GameRoot="$GameRoot" --nologo
if ($LASTEXITCODE -ne 0) { throw 'Compiler service publish failed.' }

Write-Host 'Publishing the isolated Roslyn worker...'
$workerDir = Join-Path $dist 'worker'
dotnet publish (Join-Path $sourceRoot 'src\PPGCompilerWorker\PPGCompilerWorker.csproj') -c $Configuration -o $workerDir --nologo
if ($LASTEXITCODE -ne 0) { throw 'Compiler worker publish failed.' }

Copy-Item -LiteralPath (Join-Path $sourceRoot 'config.default.json') -Destination (Join-Path $dist 'config.json') -Force
Copy-Item -LiteralPath (Join-Path $sourceRoot 'runtime.default.json') -Destination (Join-Path $dist 'runtime.json') -Force
Copy-Item -LiteralPath (Join-Path $sourceRoot 'README.md') -Destination (Join-Path $dist 'README.md') -Force
$skills = Join-Path $sourceRoot 'skills'
if (-not (Test-Path -LiteralPath (Join-Path $skills 'people-playground-modding\SKILL.md'))) { throw 'Bundled agent skill is missing.' }
Copy-Item -LiteralPath $skills -Destination (Join-Path $dist 'skills') -Recurse -Force

Write-Host 'Building the integrated native mod runtime...'
$runtime = Join-Path $dist 'runtime'
dotnet build (Join-Path $sourceRoot 'src\PPGNativeRuntime\PPGNativeRuntime.csproj') -c $Configuration -o $runtime -p:GameRoot="$GameRoot" -p:$steamBypassProperty --nologo
if ($LASTEXITCODE -ne 0) { throw 'Native runtime build failed.' }
dotnet build (Join-Path $sourceRoot 'src\PPGNativeBootstrap\PPGNativeBootstrap.csproj') -c $Configuration -o $runtime --nologo
if ($LASTEXITCODE -ne 0) { throw 'Native bootstrap build failed.' }
Write-Host 'Staging the official Unity UI Extensions binary...'
$uiCompatibility = Join-Path $sourceRoot 'vendor\UnityUIExtensions\PPGFacade.UIExtensions.dll'
if (-not (Test-Path -LiteralPath $uiCompatibility)) { throw 'Unity UI Extensions compatibility DLL is missing.' }
Copy-Item -LiteralPath $uiCompatibility -Destination $runtime -Force
Copy-Item -LiteralPath (Join-Path $sourceRoot 'vendor\UnityUIExtensions\LICENSE.md') -Destination (Join-Path $dist 'LICENSE-UnityUIExtensions.md') -Force
$hookLibraries = Join-Path $sourceRoot 'vendor\HarmonyX'
foreach ($library in @('0Harmony.dll', 'MonoMod.RuntimeDetour.dll', 'MonoMod.Utils.dll', 'Mono.Cecil.dll')) {
    Copy-Item -LiteralPath (Join-Path $hookLibraries $library) -Destination $runtime -Force
}

Write-Host 'Building the portable helper assembly and source bundle...'
$portable = Join-Path $dist 'portable-helpers'
dotnet build (Join-Path $sourceRoot 'helpers\PPGFacade.Portable\PPGFacade.Portable.csproj') -c $Configuration -o $portable -p:GameRoot="$GameRoot" --nologo
if ($LASTEXITCODE -ne 0) { throw 'Portable helper build failed.' }
$portableSource = Join-Path $portable 'source'
New-Item -ItemType Directory -Path $portableSource -Force | Out-Null
foreach ($name in @('NativeAccess.cs', 'PortableHelpers.cs')) {
    Copy-Item -LiteralPath (Join-Path $sourceRoot "helpers\PPGFacade.Portable\$name") -Destination $portableSource -Force
}
$modDevelopment = Join-Path $dist 'mod-dev'
New-Item -ItemType Directory -Path $modDevelopment -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $portable 'PPGFacade.Portable.dll'), (Join-Path $portable 'PPGFacade.Portable.xml') -Destination $modDevelopment -Force
Copy-Item -LiteralPath (Join-Path $sourceRoot 'helpers\ModTemplate\PPGMod.csproj') -Destination $modDevelopment -Force

$versionsRoot = Join-Path (Split-Path -Parent $sourceRoot) 'versions'
$targets = @()
$capabilities = @{}
if ($publishVersions -and -not (Test-Path -LiteralPath $versionsRoot)) {
    throw "Versions directory not found for -DeployVersions: $versionsRoot"
}
if ($publishVersions) {
    $targets = @(Get-ChildItem -LiteralPath $versionsRoot -Directory | Where-Object {
        Test-Path -LiteralPath (Join-Path $_.FullName 'People Playground.exe')
    } | Sort-Object Name)
    if ($targets.Count -eq 0) { throw "No People Playground version roots found under $versionsRoot" }
    foreach ($target in $targets) {
        $assembly = Join-Path $target.FullName 'People Playground_Data\Managed\Assembly-CSharp.dll'
        $profileDirectory = Join-Path $target.FullName 'FacadeMods'
        $probeCache = Join-Path $profileDirectory 'adapter-profiles'
        if (-not (Test-Path -LiteralPath $profileDirectory)) { New-Item -ItemType Directory -Path $profileDirectory | Out-Null }
        $raw = & dotnet (Join-Path $workerDir 'PPGCompilerWorker.dll') --probe $assembly $probeCache
        if ($LASTEXITCODE -ne 0) { throw "Capability probe failed for $($target.FullName): $raw" }
        $facts = ($raw -join "`n") | ConvertFrom-Json
        if ($facts.matchedAdapter -notin @('legacy127', 'modern')) { throw "No prepared adapter matches probed assembly $($target.Name) hash=$($facts.assemblySha256)." }
        $capabilities[$target.FullName] = $facts
        Write-Host "Probe $($target.Name): hash=$($facts.assemblySha256.Substring(0, 12)) cache=$($facts.probeCache) Modification=$($facts.hasModification) SpawnableModification=$($facts.hasSpawnableModification) ModdingApi=$($facts.hasModdingApi) ModernUI=$($facts.hasModListUIBehaviour) -> $($facts.matchedAdapter) adapter"
        $facts | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $profileDirectory 'adapter-profile.json') -Encoding UTF8
    }
}
$legacyTarget = $targets | Where-Object { $capabilities[$_.FullName].requiresLegacy127Runtime } | Select-Object -First 1
$legacyRuntime = Join-Path $sourceRoot 'tools\runtime-legacy'
if ($legacyTarget) {
    Write-Host "Building the shared legacy runtime against probe target $($legacyTarget.FullName)..."
    if (Test-Path -LiteralPath $legacyRuntime) { Remove-Item -LiteralPath $legacyRuntime -Recurse -Force }
    dotnet build (Join-Path $sourceRoot 'src\PPGNativeRuntime\PPGNativeRuntime.csproj') -c $Configuration -o $legacyRuntime -p:GameRoot="$($legacyTarget.FullName)" -p:Legacy127=true -p:$steamBypassProperty --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Legacy 1.27 runtime build failed.' }
}

Write-Host 'Building the independent native proxy carrier...'
$proxySource = Join-Path $sourceRoot 'native\PPGNativeProxy.c'
$proxyDef = Join-Path $sourceRoot 'native\version.def'
$gcc = Get-Command gcc -ErrorAction SilentlyContinue
if ($gcc) {
    & $gcc.Source -shared -O2 -s -o (Join-Path $runtime 'version.dll') $proxySource $proxyDef '-Wl,--enable-stdcall-fixup' -lkernel32
    if ($LASTEXITCODE -ne 0) { throw 'Native proxy compilation failed.' }
} else {
    Copy-Item -LiteralPath (Join-Path $sourceRoot 'native\prebuilt\version.dll') -Destination $runtime -Force
}
$systemVersion = Join-Path $env:SystemRoot 'System32\version.dll'
if (-not (Test-Path -LiteralPath $systemVersion)) { throw 'System version.dll was not found for API forwarding.' }
Copy-Item -LiteralPath $systemVersion -Destination (Join-Path $runtime 'version_orig.dll') -Force

Write-Host 'Publishing the integrated background control CLI...'
dotnet publish (Join-Path $sourceRoot 'src\PPGControlCli\PPGControlCli.csproj') -c $Configuration -o (Join-Path $dist 'devkit') --nologo
if ($LASTEXITCODE -ne 0) { throw 'Control CLI publish failed.' }

$securedFiles = @(
    'worker/PPGCompilerWorker.exe',
    'worker/PPGCompilerWorker.dll',
    'worker/Microsoft.CodeAnalysis.dll',
    'worker/Microsoft.CodeAnalysis.CSharp.dll'
)
$files = [ordered]@{}
foreach ($relative in $securedFiles) {
    $full = Join-Path $dist ($relative -replace '/', '\')
    if (-not (Test-Path -LiteralPath $full)) { throw "Missing build output: $relative" }
    $files[$relative] = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant()
}
@{ files = $files } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $dist 'manifest.json') -Encoding UTF8

$size = (Get-ChildItem -LiteralPath $dist -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ('Application payload: {0:N1} MB' -f ($size / 1MB))

if (-not $SkipInstaller) {
    $iss = Join-Path $sourceRoot 'installer\PPGFacade.iss'
    & $iscc $iss
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }
}

if ($publishVersions) {
    foreach ($target in $targets) {
        $running = @(Get-CimInstance Win32_Process | Where-Object {
            $_.ExecutablePath -and $_.ExecutablePath.StartsWith($target.FullName + '\', [StringComparison]::OrdinalIgnoreCase) -and
            $_.Name -match '^(People Playground\.exe|PPGModCompiler\.exe|PPGCompilerWorker\.exe)$'
        })
        if ($running.Count -gt 0) {
            throw "Cannot deploy to running version '$($target.FullName)': $($running[0].Name) PID $($running[0].ProcessId)"
        }
        $installed = Join-Path $target.FullName 'ppgModCompiler'
        $compiledMods = Join-Path $target.FullName 'CompiledMods'
        if (-not (Test-Path -LiteralPath $compiledMods)) { New-Item -ItemType Directory -Path $compiledMods | Out-Null }
        $devMods = Join-Path $target.FullName 'FacadeMods\dev'
        if (-not (Test-Path -LiteralPath $devMods)) { New-Item -ItemType Directory -Path $devMods | Out-Null }
        if (Test-Path -LiteralPath $installed) { Remove-Item -LiteralPath $installed -Recurse -Force }
        Copy-Item -LiteralPath $dist -Destination $installed -Recurse -Force
        $usesLegacyRuntime = [bool]$capabilities[$target.FullName].requiresLegacy127Runtime
        if ($usesLegacyRuntime) {
            if (-not $legacyRuntime -or -not (Test-Path -LiteralPath (Join-Path $legacyRuntime 'PPGNativeRuntime.dll'))) { throw "Legacy runtime was not built for probe target $($target.Name)" }
            Copy-Item -Path (Join-Path $legacyRuntime '*') -Destination (Join-Path $installed 'runtime') -Force
        }
        foreach ($native in @('version.dll', 'version_orig.dll')) {
            Copy-Item -LiteralPath (Join-Path $runtime $native) -Destination (Join-Path $target.FullName $native) -Force
        }
        foreach ($relative in @('runtime\PPGNativeRuntime.dll', 'worker\PPGCompilerWorker.dll', '..\version.dll')) {
            $left = if ($relative.StartsWith('..\')) { Join-Path $target.FullName ($relative.Substring(3)) } else { Join-Path $installed $relative }
            $right = if ($relative.StartsWith('..\')) { Join-Path $runtime ($relative.Substring(3)) }
                     elseif ($relative -eq 'runtime\PPGNativeRuntime.dll' -and $usesLegacyRuntime) { Join-Path $legacyRuntime 'PPGNativeRuntime.dll' }
                     else { Join-Path $dist $relative }
            $leftHash = (Get-FileHash -LiteralPath $left -Algorithm SHA256).Hash
            $rightHash = (Get-FileHash -LiteralPath $right -Algorithm SHA256).Hash
            if ($leftHash -ne $rightHash) { throw "Deployment hash mismatch for $($target.Name): $relative" }
        }
        Write-Host "Synchronized compiler and native runtime -> $($target.FullName)"
    }
} else {
    Write-Host 'Release payload ready; version copies were not modified. Pass -DeployVersions during local runtime development.'
}
