param(
    [string]$Path = "C:\Tools\NitroTouchpadGuard\capture_baseline.jsonl",
    [string]$Out  = "C:\Tools\NitroTouchpadGuard\telemetry_report.md"
)
$ErrorActionPreference = 'Stop'

function Pct($arr, [double]$p) {
    if ($arr.Count -eq 0) { return 0 }
    $s = @($arr | Sort-Object)
    $i = [math]::Floor(($s.Count - 1) * $p)
    return [double]$s[[int]$i]
}
function F([double]$v) { return [string]::Format([cultureinfo]::InvariantCulture, "{0:F1}", $v) }

# ---- parse ----
$phases = New-Object System.Collections.Generic.List[object]
$ll = New-Object System.Collections.Generic.List[object]
$ri = New-Object System.Collections.Generic.List[object]
$hid = 0
$rxT = [regex]'"t":([0-9.]+)'
$rxMsg = [regex]'"msg":(-?\d+)'
$rxX = [regex]'"x":(-?\d+)'
$rxY = [regex]'"y":(-?\d+)'
$rxDx = [regex]'"dx":(-?\d+)'
$rxDy = [regex]'"dy":(-?\d+)'
$rxFl = [regex]'"fl":(-?\d+)'
$rxDev = [regex]'"dev":"([0-9A-F]+)"'
$rxPhase = [regex]'"name":"([a-z_]+)"'

foreach ($line in [System.IO.File]::ReadLines($Path)) {
    if ($line.Contains('"meta":"phase"')) {
        $t = [double]$rxT.Match($line).Groups[1].Value
        $phases.Add([pscustomobject]@{ t = $t; name = $rxPhase.Match($line).Groups[1].Value })
        continue
    }
    if ($line.Contains('"src":"ll"')) {
        $ll.Add([pscustomobject]@{
            t = [double]$rxT.Match($line).Groups[1].Value
            msg = [int]$rxMsg.Match($line).Groups[1].Value
            x = [int]$rxX.Match($line).Groups[1].Value
            y = [int]$rxY.Match($line).Groups[1].Value
            fl = [int]$rxFl.Match($line).Groups[1].Value
        });
        continue
    }
    if ($line.Contains('"src":"ri"')) {
        $ri.Add([pscustomobject]@{
            t = [double]$rxT.Match($line).Groups[1].Value
            dev = $rxDev.Match($line).Groups[1].Value
            dx = [int]$rxDx.Match($line).Groups[1].Value
            dy = [int]$rxDy.Match($line).Groups[1].Value
            fl = [int]$rxFl.Match($line).Groups[1].Value
        });
        continue
    }
    if ($line.Contains('"src":"hid"')) { $hid++ }
}

# ---- segmenta por fase ----
function PhaseOf([double]$t) {
    $cur = 'pre'
    foreach ($p in $phases) { if ($t -ge $p.t) { $cur = $p.name } else { break } }
    return $cur
}
$groups = @{}
foreach ($e in $ll) {
    $ph = PhaseOf $e.t
    if (-not $groups.ContainsKey($ph)) { $groups[$ph] = New-Object System.Collections.Generic.List[object] }
    $groups[$ph].Add($e)
}

$md = New-Object System.Text.StringBuilder
function W($s) { [void]$md.AppendLine($s) }

W "# Relatorio de telemetria do touchpad"
W ""
W "Arquivo: ``$Path``  "
W "Eventos: LL(ponteiro)=$($ll.Count)  RawInput=$($ri.Count)  HIDReports=$hid  Fases=$($phases.Count)"
W ""
W "## Fases detectadas"
W ""
W "| fase | inicio (ms) | eventos LL | eventos/s |"
W "|---|---|---|---|"
$totalDur = if ($ll.Count -gt 0) { ($ll[-1].t - $ll[0].t) } else { 0 }
foreach ($p in $phases) {
    $g = $groups[$p.name]
    $n = if ($g) { $g.Count } else { 0 }
    W ("| {0} | {1} | {2} | {3} |" -f $p.name, (F $p.t), $n, (F ($n / 3.0)))
}
W ""

# ---- estatistica de movimento por fase ----
W "## Movimento por fase (WM_MOUSEMOVE)"
W ""
W "| fase | n | \|dx\| p50 | p95 | p99 | max | dist p95 | dist max | vel max (un/ms) | saltos>500 | >2000 |"
W "|---|---|---|---|---|---|---|---|---|---|---|"
foreach ($p in $phases) {
    $g = $groups[$p.name]
    if (-not $g -or $g.Count -lt 2) { W ("| {0} | 0 | - | - | - | - | - | - | - | - | - |" -f $p.name); continue }
    $adx = @(); $ady = @(); $dist = @(); $vel = @()
    for ($i = 1; $i -lt $g.Count; $i++) {
        $a = $g[$i - 1]; $b = $g[$i]
        if ($b.msg -ne 0x200 -or $a.msg -ne 0x200) { continue }
        $dx = [math]::Abs($b.x - $a.x); $dy = [math]::Abs($b.y - $a.y)
        $dt = $b.t - $a.t
        $d = [math]::Sqrt($dx * $dx + $dy * $dy)
        $adx += $dx; $ady += $dy; $dist += $d
        if ($dt -gt 0) { $vel += ($d / $dt) }
    }
    $jump500 = @($dist | Where-Object { $_ -gt 500 }).Count
    $jump2000 = @($dist | Where-Object { $_ -gt 2000 }).Count
    W ("| {0} | {1} | {2} | {3} | {4} | {5} | {6} | {7} | {8} | {9} | {10} |" -f `
        $p.name, $dist.Count, (F (Pct $adx .5)), (F (Pct $adx .95)), (F (Pct $adx .99)), (F (Pct $adx 1)),
        (F (Pct $dist .95)), (F (Pct $dist 1)), (F (Pct $vel 1)), $jump500, $jump2000)
}
W ""

# ---- cliques ----
W "## Botoes (LL)"
W ""
$clicks = @($ll | Where-Object { $_.msg -in @(0x201, 0x204, 0x207) })
W "Total de botoes para baixo: $($clicks.Count)"
foreach ($c in $clicks) { W ("- t={0} msg=0x{1:X} pos=({2},{3}) fl={4}" -f (F $c.t), $c.msg, $c.x, $c.y, $c.fl) }
W ""

# ---- raw input ----
W "## Raw Input"
W ""
$byDev = $ri | Group-Object dev
foreach ($g in $byDev) {
    $d = @(); foreach ($e in $g.Group) { $d += [math]::Sqrt($e.dx * $e.dx + $e.dy * $e.dy) }
    W ("- dev {0}: {1} eventos, dist p95={2}, max={3}" -f $g.Name, $g.Count, (F (Pct $d .95)), (F (Pct $d 1)))
}
if ($byDev.Count -eq 0) { W "- nenhum evento de Raw Input" }
W ""

# ---- hotspot 8x8 ----
W "## Mapa de calor de posicoes (fase de ociosidade, 8x8)"
W ""
$idle = @($ll | Where-Object { (PhaseOf $_.t) -in @('idle_ac', 'idle_start') -and $_.msg -eq 0x200 })
if ($idle.Count -gt 0) {
    $xs = $idle | ForEach-Object { $_.x }; $ys = $idle | ForEach-Object { $_.y }
    $x0 = ($xs | Measure-Object -Minimum).Minimum; $x1 = ($xs | Measure-Object -Maximum).Maximum
    $y0 = ($ys | Measure-Object -Minimum).Minimum; $y1 = ($ys | Measure-Object -Maximum).Maximum
    $grid = New-Object 'int[,]' 8, 8
    foreach ($e in $idle) {
        $gx = [math]::Min(7, [int](8 * ($e.x - $x0) / [math]::Max(1, $x1 - $x0)))
        $gy = [math]::Min(7, [int](8 * ($e.y - $y0) / [math]::Max(1, $y1 - $y0)))
        $grid[$gy, $gx]++
    }
    W "X: $x0..$x1  Y: $y0..$y1"
    W '```'
    for ($gy = 7; $gy -ge 0; $gy--) {
        $row = ""
        for ($gx = 0; $gx -lt 8; $gx++) { $row += ("{0,4}" -f $grid[$gy, $gx]) }
        W $row
    }
    W '```'
} else { W "sem dados de ociosidade" }

$md.ToString() | Set-Content -Path $Out -Encoding UTF8
$md.ToString()
