# Uses the published app the way a user would and takes screenshots. It turns a real tweak on and off again, so only run
# it on a PC you can throw away. A mistake in the XAML only shows up here, because the unit tests never open a window.
param([Parameter(Mandatory)] [string] $App, [Parameter(Mandatory)] [string] $Screenshots)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
$automation = [System.Windows.Automation.AutomationElement]
$descendants = [System.Windows.Automation.TreeScope]::Descendants
New-Item -ItemType Directory -Force $Screenshots | Out-Null

function Wait-For([string] $what, [scriptblock] $condition, [int] $seconds = 30) {
    $deadline = (Get-Date).AddSeconds($seconds)
    do {
        if ($process.HasExited) { throw "KASPAR.exe exited with code $($process.ExitCode) while waiting for: $what" }
        $found = & $condition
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

# All names on screen that match, as elements.
function Find-Named([string] $pattern) {
    $window.FindAll($descendants, [System.Windows.Automation.Condition]::TrueCondition) |
        Where-Object { $_.Current.Name -like $pattern -and -not $_.Current.IsOffscreen }
}

function Click-Button([string] $name) {
    $button = Wait-For "button '$name'" {
        Find-Named $name | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Button' } | Select-Object -First 1
    }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

$process = Start-Process $App -PassThru
$window = Wait-For 'main window' {
    $process.Refresh()
    if ($process.MainWindowTitle -eq 'KASPAR') { $automation::FromHandle($process.MainWindowHandle) }
} 60
Wait-For 'summary of enabled tweaks' { Find-Named '* of 10 tweaks on' } | Out-Null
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
Wait-For 'summary counts the tweak' { Find-Named '1 of * on' } | Out-Null

Click-Button 'What Enable End Task changes'
Click-Button 'Revert'
Click-Button 'Done - Close'

$searchBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('no such tweak')
Wait-For 'message for a search without a match' { Find-Named 'No tweaks match*' } | Out-Null

Click-Button 'History'
Wait-For 'the run in the history' { Find-Named '*Run: Enable End Task' } | Out-Null
Wait-For 'the revert in the history' { Find-Named '*Revert: Enable End Task' } | Out-Null
Save-Screenshot '4-history'

if ($process.HasExited) { throw "KASPAR.exe exited with code $($process.ExitCode)" }
Stop-Process -Id $process.Id
