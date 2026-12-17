param(
    [Parameter(Mandatory)][string]$GameDir,
    [string]$Assemblies
)

$ErrorActionPreference = 'Stop'
if (-not $Assemblies) { $Assemblies = "$PSScriptRoot\..\Get Back To Work!\Assemblies" }
$GameDir = (Resolve-Path -LiteralPath $GameDir).Path
[void][Reflection.Assembly]::LoadFrom("$GameDir\Mono.Cecil.dll")

# Check the shipped DLLs against the actual game, including optional arguments
# baked into call sites by the compiler.
$missing = @()
foreach ($target in 'Client', 'Server') {
    $game = if ($target -eq 'Client') { 'Barotrauma' } else { 'DedicatedServer' }
    $resolver = [Mono.Cecil.DefaultAssemblyResolver]::new()
    $resolver.AddSearchDirectory($GameDir)
    $options = [Mono.Cecil.ReaderParameters]::new()
    $options.AssemblyResolver = $resolver
    $path = (Resolve-Path -LiteralPath "$Assemblies\GetBackToWork.$target.dll").Path
    $module = [Mono.Cecil.ModuleDefinition]::ReadModule($path, $options)
    try {
        $members = @($module.GetMemberReferences() | Where-Object {
            $_.DeclaringType.Scope.Name -in $game, 'BarotraumaCore'
        })
        if (-not ($members | Where-Object { $_.DeclaringType.Scope.Name -eq $game })) {
            throw "$target has no references to $game"
        }
        foreach ($member in $members) {
            if ($null -eq $member.Resolve()) { $missing += "$target - $($member.FullName)" }
        }
        Write-Output "$target - checked $($members.Count) game references"
    }
    finally {
        $module.Dispose()
        $resolver.Dispose()
    }
}
if ($missing.Count) { throw ("Unresolved game references`n" + ($missing -join "`n")) }
