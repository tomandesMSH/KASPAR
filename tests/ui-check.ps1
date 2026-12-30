# Uses the published app the way a user would and takes screenshots. It turns a real tweak on and off again, so only run
# it on a PC you can throw away. A mistake in the XAML only shows up here, because the unit tests never open a window.
param([Parameter(Mandatory)] [string] $App, [Parameter(Mandatory)] [string] $Screenshots)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
$automation = [System.Windows.Automation.AutomationElement]
$descendants = [System.Windows.Automation.TreeScope]::Descendants
New-Item -ItemType Directory -Force $Screenshots | Out-Null

# Tooltips, menus and dialogs can close while they are being read. That is no error, just a reason to look again.
function Test-Vanished($problem) {
    $problem.Exception.GetBaseException() -is [System.Windows.Automation.ElementNotAvailableException]
}

function Wait-For([string] $what, [scriptblock] $condition, [int] $seconds = 30) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do {
        if ($process.HasExited) { throw "KASPAR.exe exited with code $($process.ExitCode) while waiting for: $what" }
        $found = try { & $condition } catch { if (Test-Vanished $_) { $null } else { throw } }
        if ($found) { Write-Host "OK: $what"; return $found }
        Start-Sleep -Milliseconds 500
    } until ((Get-Date) -gt $deadline)
    Save-Screenshot 'failed'
    throw "Not found: $what"
}

function Save-Screenshot([string] $name) {
    $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bitmap = [System.Drawing.Bitmap]::new($bounds.Width, $bounds.Height)
    [System.Drawing.Graphics]::FromImage($bitmap).CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
    $bitmap.Save((Join-Path (Resolve-Path $Screenshots) "$name.png"))
}

# All names on screen that match, as elements. Menus open in a window of their own, so every window of the app counts.
function Find-Named([string] $pattern) {
    $ofApp = [System.Windows.Automation.PropertyCondition]::new($automation::ProcessIdProperty, $process.Id)
    $automation::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $ofApp) |
        ForEach-Object {
            try { $_.FindAll($descendants, [System.Windows.Automation.Condition]::TrueCondition) }
            catch { if (-not (Test-Vanished $_)) { throw } }
        } |
        Where-Object {
            try { $_.Current.Name -like $pattern -and -not $_.Current.IsOffscreen }
            catch { if (Test-Vanished $_) { $false } else { throw } }
        }
}

# How many tweaks the text under the title counts as on. Windows may have some of them on from the start.
function Get-OnCount {
    $summary = Find-Named '* of * tweaks on' | Select-Object -First 1
    if ($summary) { [int] $summary.Current.Name.Split(' ')[0] } else { -1 }
}

function Click-Button([string] $name, [string] $type = 'Button') {
    $button = Wait-For "$type '$name'" {
        Find-Named $name | Where-Object { $_.Current.ControlType.ProgrammaticName -eq "ControlType.$type" } | Select-Object -First 1
    }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

# A program for the Startup Apps tool to find. The machine is thrown away afterwards.
$startupName = 'KASPAR UI check'
$currentVersion = 'HKCU:\Software\Microsoft\Windows\CurrentVersion'
if (-not (Test-Path "$currentVersion\Run")) { New-Item "$currentVersion\Run" -Force | Out-Null }
Set-ItemProperty "$currentVersion\Run" $startupName '"C:\Windows\System32\notepad.exe"'

$process = Start-Process $App -PassThru
$window = Wait-For 'main window' {
    $process.Refresh()
    if ($process.MainWindowTitle -eq 'KASPAR') { $automation::FromHandle($process.MainWindowHandle) }
} 60
foreach ($asset in 'kasparlogo.png', 'AppIcon.ico') {
    if (-not (Test-Path (Join-Path (Split-Path $App) "Assets/$asset"))) { throw "$asset is missing in the published app." }
}
Wait-For 'summary of enabled tweaks' { Find-Named '* of 23 tweaks on' } | Out-Null
$onAtStart = Get-OnCount
Wait-For 'cards of the first category, which is open on a new PC' { Find-Named 'Remove Lock Screen Ads' } | Out-Null
Save-Screenshot '1-start'

$searchBox = Wait-For 'search box' {
    $byId = [System.Windows.Automation.PropertyCondition]::new($automation::AutomationIdProperty, 'SearchBox')
    $isEdit = [System.Windows.Automation.PropertyCondition]::new(
        $automation::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)
    $box = $window.FindFirst($descendants, $byId)
    if ($box) { $box.FindFirst([System.Windows.Automation.TreeScope]::Subtree, $isEdit) }
}
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('end task')
Wait-For 'the matching tweak' { Find-Named 'Enable End Task' } | Out-Null
if (Find-Named 'Remove ask Copilot') { throw 'The search shows a tweak that does not match.' }
Save-Screenshot '2-search'

Click-Button 'What Enable End Task changes'
Wait-For 'registry path in the details' { Find-Named 'HKEY_CURRENT_USER\*TaskbarDeveloperSettings' } | Out-Null
Wait-For 'details of a tweak that is off' { Find-Named 'Now: not set*When on: 1*' } | Out-Null
Save-Screenshot '3-details'
Click-Button 'Run'
Click-Button 'Done - Close'
Wait-For 'summary counts the tweak' { (Get-OnCount) -eq $onAtStart + 1 } | Out-Null

Click-Button 'What Enable End Task changes'
Click-Button 'Revert'
Click-Button 'Done - Close'

$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('no such tweak')
Wait-For 'message for a search without a match' { Find-Named 'No tweaks match*' } | Out-Null

Click-Button 'History'
Wait-For 'the run in the history' { Find-Named '*Run: Enable End Task' } | Out-Null
Wait-For 'the revert in the history' { Find-Named '*Revert: Enable End Task' } | Out-Null
Save-Screenshot '4-history'
# By id, because the window's own close button has the same name.
$close = Wait-For 'close button of the history' {
    Find-Named 'Close' | Where-Object { $_.Current.AutomationId -eq 'CloseButton' } | Select-Object -First 1
}
$close.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('taskbar')
Wait-For 'the File Explorer and taskbar category' { Find-Named 'Show Hidden Files' } | Out-Null
Save-Screenshot '5-explorer-and-taskbar'
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('')

# As text, because Wait-For would take the number 0 for "not found".
$onBefore = [int] (Wait-For 'summary before the preset' { $count = Get-OnCount; if ($count -ge 0) { "$count" } })
Click-Button 'Presets'
Wait-For 'the presets' { Find-Named 'Less ads and tracking' } | Out-Null
Save-Screenshot '6-presets'
Click-Button 'Gaming' 'MenuItem'
$box = Wait-For 'a tweak of the preset' {
    Find-Named 'Disable Setup Reminders: *On' |
        Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.CheckBox' } | Select-Object -First 1
}
Save-Screenshot '7-preset-preview'
$box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
$apply = Wait-For 'apply button' { Find-Named 'Apply (*' | Select-Object -First 1 }
$chosen = [int] ($apply.Current.Name -replace '\D')
Click-Button 'Apply (*'
Click-Button 'Done - Close'
Wait-For "summary counts the $chosen tweaks left in the preset" { (Get-OnCount) -eq $onBefore + $chosen } | Out-Null
Save-Screenshot '8-end'

Click-Button 'Go to System & Performance'
Wait-For 'the card of a tool after a click in the sidebar' { Find-Named 'Open Startup Apps' } | Out-Null
Start-Sleep -Seconds 1 # until it has stopped scrolling
Save-Screenshot '9-sidebar'
Click-Button 'Open Startup Apps'
$toggle = $null
$switch = Wait-For 'switch of the startup program' {
    Find-Named "$startupName*" |
        Where-Object { $_.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref] $toggle) } | Select-Object -First 1
}
$switch.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
Start-Sleep -Seconds 1
Save-Screenshot '10-startup-apps'
Click-Button 'Save'
Wait-For 'result in the status line' { Find-Named "Startup Apps: turned off $startupName" } | Out-Null
$state = (Get-ItemProperty "$currentVersion\Explorer\StartupApproved\Run").$startupName
if ($state[0] -ne 3) { throw "The startup program is not turned off: $state" }

# From a search without a match, so the click also has to end the search.
$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('no such tweak')
Wait-For 'the search before the click in the sidebar' { Find-Named 'No tweaks match*' } | Out-Null
Click-Button 'Go to Privacy & Ads'
Start-Sleep -Seconds 1
Click-Button 'What Disable Recall Snapshots changes'
Click-Button 'Run'
Click-Button 'Done - Close'
Wait-For 'the restart bar' { Find-Named 'Restart the PC to finish' } | Out-Null
Save-Screenshot '11-restart-bar'

if ($process.HasExited) { throw "KASPAR.exe exited with code $($process.ExitCode)" }
Stop-Process -Id $process.Id
