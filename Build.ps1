#requires -Version 7.2
param(
    [Parameter(Mandatory)][string]$GameDir,
    [string]$LuaCsDir = "$env:LOCALAPPDATA\Daedalic Entertainment GmbH\Barotrauma\WorkshopMods\Installed\2559634234"
)

$ErrorActionPreference = 'Stop'
$GameDir = (Resolve-Path -LiteralPath $GameDir).Path
$LuaCsDir = (Resolve-Path -LiteralPath $LuaCsDir).Path
$package = "$PSScriptRoot\Get Back To Work!"
$version = ([xml](Get-Content -Raw -LiteralPath "$package\filelist.xml")).contentpackage.gameversion
$output = [IO.Directory]::CreateDirectory("$PSScriptRoot\output\Assemblies").FullName

# Use Roslyn from PowerShell with the game's own .NET runtime references.
$common = 'System.Private.CoreLib', 'System.Runtime', 'System.Linq', 'System.Collections', 'System.Collections.Immutable',
    'System.Text.Json', 'netstandard', 'XNATypes', '0Harmony', 'Farseer.NetStandard', 'MonoGame.Framework.Windows.NetStandard' |
    ForEach-Object { "$GameDir\$_.dll" }
$options = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new(
    [Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary
).WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release).WithDeterministic($true)

# Match CrewPlugin's IgnoresAccessChecksTo attributes. Using the original game
# assemblies keeps protected AIObjective overrides at their real visibility.
$options = $options.WithMetadataImportOptions([Microsoft.CodeAnalysis.MetadataImportOptions]::All)
$flags = $options.GetType().GetProperty('TopLevelBinderFlags', [Reflection.BindingFlags]'Instance,NonPublic')
$flags.SetValue($options, [Enum]::Parse($flags.PropertyType, 'IgnoreAccessibility'))

foreach ($target in 'Client', 'Server') {
    $game = if ($target -eq 'Client') { 'Barotrauma' } else { 'DedicatedServer' }
    $actual = [Reflection.AssemblyName]::GetAssemblyName("$GameDir\$game.dll").Version
    if ($actual -ne [version]$version) { throw "$game.dll is $actual, expected $version" }
    $paths = $common + @("$GameDir\$game.dll", "$GameDir\BarotraumaCore.dll",
        "$LuaCsDir\Windows\$target\LuaCsForBarotraumaPlugin$target.dll")
    [Microsoft.CodeAnalysis.MetadataReference[]]$references = foreach ($path in $paths) {
        [Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($path)
    }
    $files = Get-ChildItem -LiteralPath "$PSScriptRoot\CSharp\Shared", "$PSScriptRoot\CSharp\$target" -Filter '*.cs' -File
    [Microsoft.CodeAnalysis.SyntaxTree[]]$trees = foreach ($file in $files | Sort-Object FullName) {
        [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($file.FullName), $null, $file.Name)
    }
    $name = "GetBackToWork.$target"
    $compilation = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create($name, $trees, $references, $options)
    $stream = [IO.File]::Create("$output\$name.dll")
    try { $result = $compilation.Emit($stream) }
    finally { $stream.Dispose() }
    $result.Diagnostics | Where-Object Severity -in 'Error', 'Warning' | ForEach-Object ToString
    if (-not $result.Success) { throw "Compilation failed for $target" }
}

& "$PSScriptRoot\tests\Test-GameApi.ps1" -GameDir $GameDir -Assemblies $output
foreach ($target in 'Client', 'Server') {
    Copy-Item -LiteralPath "$output\GetBackToWork.$target.dll" -Destination "$package\Assemblies"
}
