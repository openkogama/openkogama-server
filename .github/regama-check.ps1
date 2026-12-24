param([string]$Clients, [string]$Server, [string]$Out, [string]$Template = "city", [int]$Timeout = 180)
$ErrorActionPreference = "Stop"
$Server = (Resolve-Path $Server).Path
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$work = Join-Path $env:RUNNER_TEMP "regama"
New-Item -ItemType Directory -Force $work | Out-Null
$serverLog = Join-Path $work "server.log"
$result = [ordered]@{ clients = $Clients; checks = [ordered]@{} }
. (Join-Path $PSScriptRoot "windows-clients.ps1")

function Get-Regama($kind) {
    $dir = Join-Path $work $kind
    if (Test-Path $dir) { return $dir }
    if ($kind -eq "new") {
        $zip = Join-Path $work "new.zip"
        Invoke-WebRequest "https://cdn.regama.xyz/standalone/0.0.15/Regama.zip" -OutFile $zip -UseBasicParsing
        Expand-Archive $zip $dir
        return $dir
    }
    $files = (Invoke-RestMethod "https://archive.org/metadata/regama-old-folder").files | Where-Object { $_.source -eq "original" -and $_.name -match "^Regama backup/Game/(Regama\.exe|Regama_Data/|.*Version\.meta)" -and $_.name -notmatch "output_log" }
    foreach ($file in $files) {
        $path = Join-Path $dir ($file.name.Substring("Regama backup/Game/".Length) -replace "/", "\")
        New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
        $url = "https://archive.org/download/regama-old-folder/" + (($file.name.Split("/") | ForEach-Object { [uri]::EscapeDataString($_) }) -join "/")
        curl.exe -sSfL --retry 5 --retry-all-errors -o $path $url
        if ((Get-Item $path).Length -ne [long]$file.size) { throw "$($file.name) came broken" }
    }
    if ($kind -eq "fixed") {
        $code = Join-Path $dir "Regama_Data\Managed\Assembly-CSharp.dll"
        Copy-Item $code "$code.original"
        & (Join-Path $Server "openkogama-server.exe") client fix "$code.original" $code colossus-laser world-switch teleport camera low-latency use-icon | Set-Content (Join-Path $Out "fixes.txt")
    }
    return $dir
}

function Start-Regama($name, $kind, $world, $mode, $number) {
    $dir = Get-Regama $kind
    $exe = Get-ChildItem $dir -Recurse -Filter "Regama.exe" | Select-Object -First 1
    $session = "http://127.0.0.1:8080/session?mode=$mode&world=$world&client=1.25.12.280&profile=$number"
    if ($kind -eq "new") { $session += "&unity=6000.4.10f1" } else { $session += "&unity=5.1.1f1" }
    $session += "&transport=ws&platform=windows"
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.UseShellExecute = $false
    $psi.EnvironmentVariables["http_proxy"] = "http://127.0.0.1:8081"
    $psi.EnvironmentVariables["no_proxy"] = "127.0.0.1,localhost"
    $psi.FileName = $exe.FullName
    $psi.WorkingDirectory = $exe.DirectoryName
    $psi.Arguments = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($session)) + " -screen-fullscreen 0 -screen-width 960 -screen-height 600 -logFile `"$(Join-Path $work "$name-client.log")`""
    $process = [System.Diagnostics.Process]::Start($psi)
    $client = [ordered]@{ name = $name; version = $kind; unity = "5"; process = $process; stage = "started"; peer = $null; window = [IntPtr]::Zero }
    for ($i = 0; $i -lt 60 -and $client.window -eq [IntPtr]::Zero -and -not $process.HasExited; $i++) { Start-Sleep 1; $process.Refresh(); $client.window = $process.MainWindowHandle }
    if ($client.window -ne [IntPtr]::Zero) { [Win]::Place($client.window, 0, 0, 960, 600) }
    return $client
}

function Shot-Screen($label) {
    $area = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bitmap = New-Object System.Drawing.Bitmap $area.Width, $area.Height
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen(0, 0, 0, 0, $bitmap.Size)
    $bitmap.Save((Join-Path $Out "$label.png"), [System.Drawing.Imaging.ImageFormat]::Png)
}

function Press-Word($client, $word) {
    $path = Join-Path $Out "$($client.name)-menu-$word.png"
    $bitmap = [Win]::Capture($client.window)
    $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    $found = & (Join-Path $PSScriptRoot "ocr.ps1") -Image $path -Word $word | Select-Object -Last 1
    if (-not $found) { return $false }
    $point = $found.Split(' ') | ForEach-Object { [int]$_ }
    [Win]::Click($client.window, $point[0], $point[1])
    Write-Host "$($client.name): clicked $word at $($point[0]),$($point[1])"
    return $true
}

$data = Join-Path $work "data"
New-Item -ItemType Directory -Force $data | Out-Null
'{"publicUrl":"http://127.0.0.1:8080"}' | Set-Content (Join-Path $data "server.json")
$serverProcess = Start-Process (Join-Path $Server "openkogama-server.exe") -WorkingDirectory $data -RedirectStandardOutput $serverLog -RedirectStandardError (Join-Path $work "server-errors.log") -PassThru -NoNewWindow
if (-not (Wait-Log "server ready" 0 90)) { throw "server did not start" }
$world = (Invoke-RestMethod -Method Post "http://127.0.0.1:8080/api/worlds?name=$Template&template=$Template" -Body "").id
$running = @()
try {
    $number = 1
    foreach ($kind in $Clients.Split(",")) {
        $mark = (Log).Count
        $client = Start-Regama $kind $kind $world "play" $number
        $running += $client
        $null = Enter-World $client $mark
        $result.checks["$kind joined"] = $client.stage
        Shot-Screen "$kind-0-screen"
        Start-Sleep 15
        Shot $client "1-world"
        for ($try = 0; $try -lt 6; $try++) {
            if (Press-Word $client "PLAY") { $result.checks["$kind play button"] = $true; break }
            $null = Press-Word $client "JOIN"
            Start-Sleep 4
        }
        Start-Sleep 8
        Shot $client "2-playing"
        $number++
    }
    foreach ($client in $running) {
        $kind = $client.name
        [Win]::Hold($client.window, 0x57, 1500)
        Start-Sleep 2
        Shot $client "3-moved"
        $before = (Log).Count
        foreach ($open in 0x54, 0x0D) {
            [Win]::Hold($client.window, $open, 250)
            Start-Sleep 2
            Shot $client "4-open-$open"
            foreach ($key in [Text.Encoding]::ASCII.GetBytes("HELLO")) { [Win]::Hold($client.window, $key, 120) }
            Start-Sleep 1
            Shot $client "4-typed-$open"
            [Win]::Hold($client.window, 0x0D, 250)
            Start-Sleep 2
            if ((Log)[$before..((Log).Count)] -match "hello") { break }
        }
        $result.checks["$kind chat"] = [bool](Wait-Log "hello" $before 8)
        Start-Sleep 2
        foreach ($other in $running) { [Win]::SetForegroundWindow($other.window) | Out-Null; Start-Sleep 2; Shot $other "4-chat-$kind" }
        $result.checks["$kind still runs"] = -not $client.process.HasExited
    }
    foreach ($client in $running) { Stop-Client $client }
    if ($running.Count -eq 1) {
        $mark = (Log).Count
        $client = Start-Regama "$Clients-edit" $Clients $world "edit" 1
        $running += $client
        $null = Enter-World $client $mark
        $result.checks["edit joined"] = $client.stage
        Start-Sleep 20
        Shot $client "5-edit"
        $result.checks["edit still runs"] = -not $client.process.HasExited
    }
} finally {
    foreach ($client in $running) { Stop-Client $client }
    Stop-Process -Id $serverProcess.Id -Force -ErrorAction SilentlyContinue
    Start-Sleep 2
    $result.reports = @((Log) | Where-Object { $_ -match "exception|failed|no server operation|rejected|dropped|not handled" } | Select-Object -First 60)
    $result | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $Out "result.json")
    Copy-Item $serverLog $Out -ErrorAction SilentlyContinue
    Get-ChildItem $work -Filter "*-client.log" -ErrorAction SilentlyContinue | Copy-Item -Destination $Out
    Write-Host ($result | ConvertTo-Json -Depth 5)
}
