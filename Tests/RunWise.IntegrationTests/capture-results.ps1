# Runs each integration test (INT-001 ... INT-019) on its own and saves its console output as a
# terminal-style picture: TestResults\Screenshots\INT-xxx.png, for the "Automated Test Result"
# figures in Appendix E. Lines wrap at -Wrap characters (default 56), so the picture stays readable
# in a 3-inch-wide figure box; use -Wrap 125 for a wide, full-screen picture.
#
#   powershell -ExecutionPolicy Bypass -File Tests\RunWise.IntegrationTests\capture-results.ps1
#   powershell -ExecutionPolicy Bypass -File Tests\RunWise.IntegrationTests\capture-results.ps1 -Ids INT-003,INT-015

param([string[]]$Ids = (1..19 | ForEach-Object { 'INT-{0:D3}' -f $_ }), [int]$Wrap = 56)

$Ids = $Ids | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ }   # -File passes "a,b" as one string
Add-Type -AssemblyName System.Drawing
$project = $PSScriptRoot
$outDir  = Join-Path $project 'TestResults\Screenshots'
New-Item -ItemType Directory -Force $outDir | Out-Null

Write-Host 'Building...'
dotnet build $project -v q --nologo | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }

function Save-TerminalPng([string[]]$lines, [string]$path) {
    $font   = New-Object System.Drawing.Font('Consolas', 13)
    $bold   = New-Object System.Drawing.Font('Consolas', 13, [System.Drawing.FontStyle]::Bold)
    $pad = 18; $lineH = 21; $titleH = 30
    $probe = [System.Drawing.Graphics]::FromImage((New-Object System.Drawing.Bitmap(1, 1)))
    $charW = $probe.MeasureString(('M' * 50), $font, 10000, [System.Drawing.StringFormat]::GenericTypographic).Width / 50
    $width = [int]($pad * 2 + $charW * ($Wrap + 1))
    $height = $titleH + $pad * 2 + $lineH * $lines.Count
    $bmp = New-Object System.Drawing.Bitmap($width, $height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::ClearTypeGridFit
    $g.Clear([System.Drawing.Color]::FromArgb(12, 12, 12))
    # title bar
    $g.FillRectangle((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(45, 45, 48))), 0, 0, $width, $titleH)
    $g.DrawString('Windows PowerShell - RunWise.IntegrationTests', $font, [System.Drawing.Brushes]::Gainsboro, 10, 5)
    $white  = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(204, 204, 204))
    $green  = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(22, 198, 12))
    $red    = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(231, 72, 86))
    $yellow = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(249, 241, 165))
    $cyan   = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(97, 214, 214))
    $y = $titleH + $pad
    foreach ($l in $lines) {
        $brush = $white; $f = $font
        if ($l -match '^PS ')                        { $brush = $yellow }
        elseif ($l -match '^\s*Passed|Passed:')      { $brush = $green; $f = $bold }
        elseif ($l -match '^\s*Failed|Failed:|FAIL') { $brush = $red;   $f = $bold }
        elseif ($l -match '^\s*\[INT-')              { $brush = $cyan }
        $g.DrawString($l, $f, $brush, $pad, $y)
        $y += $lineH
    }
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}

function Split-Long([string]$s, [int]$max = $Wrap) {
    if ($s.Length -le $max) { return ,$s }
    $out = @(); $indent = '      '
    while ($s.Length -gt $max) {
        $cut = $s.LastIndexOf(' ', $max); if ($cut -lt $max / 3) { $cut = $max }
        $out += $s.Substring(0, $cut); $s = $indent + $s.Substring($cut).TrimStart()
    }
    $out + $s
}

$summary = @()
foreach ($id in $Ids) {
    $cmd = "dotnet test Tests\RunWise.IntegrationTests --filter `"DisplayName~[$id]`" --logger `"console;verbosity=detailed`""
    $raw = & dotnet test $project --no-build --nologo --filter "DisplayName~[$id]" --logger 'console;verbosity=detailed' 2>&1 | ForEach-Object { "$_" }
    # keep the test result lines and the summary, drop build/adapter noise
    $keep = $raw | Where-Object {
        $_ -match '^\s*(Passed|Failed|Skipped) \[INT-|^\s*\[INT-|Error Message|Sign-in failed|Assert|^\s*(Total tests|Passed|Failed|Skipped):|Total time|Test Run (Successful|Failed)'
    } | Where-Object { $_ -notmatch '^\[xUnit' }
    $date = Get-Date -Format 'MM/dd/yyyy hh:mm tt'
    $lines = @(Split-Long "PS C:\RunWise> $cmd") + @('', "Test run for RunWise.IntegrationTests.dll", "(.NET 10)  -  $date", '')
    foreach ($k in $keep) { $lines += Split-Long $k.TrimEnd() }
    $png = Join-Path $outDir "$id.png"
    Save-TerminalPng $lines $png
    $result = if ($raw -match "^\s*Passed \[$id\]") { 'Passed' } elseif ($raw -match "^\s*Skipped \[$id\]") { 'Skipped' } else { 'Failed' }
    $summary += [pscustomobject]@{ Test = $id; Result = $result; Picture = $png }
    Write-Host "$id  $result"
}
$summary | Format-Table -AutoSize
