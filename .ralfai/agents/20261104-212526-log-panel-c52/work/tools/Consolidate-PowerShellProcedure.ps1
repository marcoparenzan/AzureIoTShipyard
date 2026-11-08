<#
.SYNOPSIS
    Migra una implementazione PowerShell da più file step a procedure.ps1.
.DESCRIPTION
    Strumento one-shot mantenuto per procedure future/esterne. Valida manifest,
    percorsi e sintassi prima di rimuovere la vecchia cartella steps.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory, ValueFromPipeline)]
    [string[]]$ImplementationPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

foreach ($inputPath in $ImplementationPath) {
    # Tutti i target sono risolti una sola volta e validati rispetto al root.
    $root = [IO.Path]::GetFullPath($inputPath)
    $manifestPath = Join-Path $root 'procedure.json'
    $stepsPath = Join-Path $root 'steps'
    $outputPath = Join-Path $root 'procedure.ps1'

    if (-not [IO.File]::Exists($manifestPath)) { throw "Manifest non trovato: $manifestPath" }
    if (-not [IO.Directory]::Exists($stepsPath)) { throw "Cartella steps non trovata: $stepsPath" }
    if ([IO.File]::Exists($outputPath)) { throw "Il file di destinazione esiste gia: $outputPath" }

    $manifest = Get-Content -Raw $manifestPath | ConvertFrom-Json
    $stepIds = @($manifest.steps | ForEach-Object { [string]$_.id })
    $quotedIds = ($stepIds | ForEach-Object { "'$($_.Replace("'", "''"))'" }) -join ', '
    $lines = [System.Collections.Generic.List[string]]::new()
    # Il file consolidato mantiene ValidateSet e importa lo stesso runtime comune.
    $lines.Add('param(')
    $lines.Add('    [Parameter(Mandatory)]')
    $lines.Add("    [ValidateSet($quotedIds)]")
    $lines.Add('    [string]$StepId')
    $lines.Add(')')
    $lines.Add('')
    $lines.Add('$env:SHIPYARD_STEP_ID = $StepId')
    $lines.Add(". (Join-Path `$PSScriptRoot '..\..\_shared\powershell\Shipyard.Common.ps1')")
    $lines.Add('')

    foreach ($step in $manifest.steps) {
        # Ogni vecchio body diventa una funzione; l'import condiviso non viene duplicato.
        $sourcePath = [IO.Path]::GetFullPath((Join-Path $root $step.script))
        if (-not $sourcePath.StartsWith($stepsPath + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Lo script non appartiene alla cartella steps: $sourcePath"
        }
        if (-not [IO.File]::Exists($sourcePath)) { throw "Script non trovato: $sourcePath" }

        $sourceLines = [IO.File]::ReadAllLines($sourcePath)
        if ($sourceLines.Count -eq 0 -or $sourceLines[0] -notmatch 'Shipyard\.Common\.ps1') {
            throw "Lo script non importa Shipyard.Common.ps1 come prima istruzione: $sourcePath"
        }
        $body = @($sourceLines | Select-Object -Skip 1)
        while ($body.Count -gt 0 -and [string]::IsNullOrWhiteSpace($body[0])) { $body = @($body | Select-Object -Skip 1) }

        $functionName = "Invoke-Step$($step.id)"
        $lines.Add("function $functionName {")
        foreach ($line in $body) {
            if ($line.Length -eq 0) { $lines.Add('') }
            else { $lines.Add("    $line") }
        }
        $lines.Add('}')
        $lines.Add('')

        $step.script = 'procedure.ps1'
        if ($step.PSObject.Properties.Name -contains 'arguments') {
            $step.arguments = @('-StepId', [string]$step.id)
        }
        else {
            $step | Add-Member -NotePropertyName arguments -NotePropertyValue @('-StepId', [string]$step.id)
        }
    }

    $lines.Add('switch ($StepId) {')
    foreach ($stepId in $stepIds) { $lines.Add("    '$stepId' { Invoke-Step$stepId }") }
    $lines.Add('}')

    $content = [string]::Join([Environment]::NewLine, $lines) + [Environment]::NewLine
    $temporaryOutput = "$outputPath.tmp"
    # Il parser PowerShell valida il temporaneo prima di qualsiasi modifica distruttiva.
    [IO.File]::WriteAllText($temporaryOutput, $content, [Text.UTF8Encoding]::new($false))
    $tokens = $null
    $parseErrors = $null
    [Management.Automation.Language.Parser]::ParseFile($temporaryOutput, [ref]$tokens, [ref]$parseErrors) | Out-Null
    if ($parseErrors.Count -gt 0) {
        [IO.File]::Delete($temporaryOutput)
        throw "Il file consolidato non supera il parser PowerShell: $($parseErrors[0].Message)"
    }

    if ($PSCmdlet.ShouldProcess($root, 'Consolida gli step PowerShell')) {
        [IO.File]::Move($temporaryOutput, $outputPath)
        [IO.File]::WriteAllText(
            $manifestPath,
            ($manifest | ConvertTo-Json -Depth 30) + [Environment]::NewLine,
            [Text.UTF8Encoding]::new($false))

        # Ultima difesa: la directory eliminata deve restare sotto l'implementazione.
        $resolvedSteps = [IO.Path]::GetFullPath($stepsPath)
        if (-not $resolvedSteps.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Rifiutata eliminazione fuori implementazione: $resolvedSteps"
        }
        [IO.Directory]::Delete($resolvedSteps, $true)
    }
    elseif ([IO.File]::Exists($temporaryOutput)) {
        [IO.File]::Delete($temporaryOutput)
    }
}
