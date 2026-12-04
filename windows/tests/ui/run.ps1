# Drives the real OpenBoard.exe with the WinApp CLI (winapp ui …), in a light and a dark run, against a
# seeded store in %TEMP%. Each step checks what the app shows (by AutomationId) and, where it changes
# data, what the store holds, read back through the openboard command. Every screen is captured to
# -Out as <theme>-<nn>-<name>.png. Exits 1 if any step failed.
param(
    [Parameter(Mandatory)] [string] $App,      # folder with OpenBoard.exe and openboard.exe
    [Parameter(Mandatory)] [string] $Out       # folder for screenshots and the log
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$exe = Join-Path $App 'OpenBoard.exe'
$command = Join-Path $App 'openboard.exe'
$script:failures = @()
$script:shot = 0

function Winapp {
    $output = & winapp @args 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "winapp $($args -join ' ') failed:`n$output" }
    return $output
}

function Ui([string] $verb) { Winapp ui $verb @args --app $script:appId }
function Wait([string] $selector, [int] $timeout = 10000) { Ui wait-for $selector --timeout $timeout | Out-Null }
function Gone([string] $selector, [int] $timeout = 10000) { Ui wait-for $selector --gone --timeout $timeout | Out-Null }
function Click([string] $selector) { Ui click $selector | Out-Null }
function Keys([string] $keys) { Ui focus | Out-Null; Ui send-keys $keys --via send-input | Out-Null; Start-Sleep -Milliseconds 400 }
function Type([string] $selector, [string] $text) { Ui set-value $selector $text | Out-Null }

function Shot([string] $name, [switch] $Screen) {
    $script:shot++
    $file = Join-Path $Out ('{0}-{1:d2}-{2}.png' -f $script:theme, $script:shot, $name)
    Start-Sleep -Milliseconds 700
    if ($Screen) { Ui screenshot --capture-screen --output $file | Out-Null } else { Ui screenshot --output $file | Out-Null }
}

function Agent {
    $output = & $command --store $script:store @args 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "openboard $($args -join ' ') failed:`n$output" }
    return $output | ConvertFrom-Json
}

function Step([string] $name, [scriptblock] $body) {
    try {
        & $body
        Write-Host "PASS $script:theme $name"
    } catch {
        Write-Host "FAIL $script:theme $name`n$($_.Exception.Message)"
        $script:failures += "$script:theme $name"
        try { Keys 'esc'; Keys 'esc' } catch { }
    }
}

foreach ($theme in @('light', 'dark')) {
    $script:theme = $theme
    $script:shot = 0
    $folder = Join-Path $env:TEMP "openboard-ui-$theme"
    Remove-Item -Recurse -Force $folder -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $script:store = Join-Path $folder 'OpenBoard.sqlite'
    $env:APP_STORE = $script:store
    $env:APP_SEED = '1'
    $env:APP_SET = "appearance=$theme,launchPage=home"
    $process = Start-Process -FilePath $exe -PassThru
    $script:appId = "$($process.Id)"

    Step 'launch shows Home' {
        Wait 'home-greeting' 30000
        Wait 'home-overdue'
        Wait 'home-task-WEB-4'
        Shot 'home'
    }

    Step 'project overview' {
        Click 'spacebar-project-WEB'
        Keys 'ctrl+1'
        Wait 'overview-stats'
        Shot 'overview'
    }

    Step 'kanban board' {
        Keys 'ctrl+2'
        Wait 'board'
        Wait 'card-WEB-4'
        Shot 'board'
    }

    Step 'task panel details and history' {
        Click 'card-WEB-7'
        Wait 'task-panel'
        Wait 'panel-title'
        Shot 'task-panel'
        Click 'panel-tab-history'
        Wait 'panel-history'
        Shot 'task-history'
        Click 'panel-tab-details'
    }

    Step 'edit the title in the panel' {
        Type 'panel-title' 'Write the About page, take two'
        Click 'panel-tab-history'
        Click 'panel-tab-details'
        Start-Sleep -Seconds 3
        $task = Agent show WEB-7
        if ($task.title -ne 'Write the About page, take two') { throw "title is '$($task.title)'" }
        Click 'panel-close'
        Gone 'task-panel'
    }

    Step 'create a work item with the sheet' {
        Keys 'ctrl+n'
        Wait 'task-sheet'
        Type 'sheet-title' 'Made by the UI test'
        Shot 'new-task-sheet' -Screen
        Keys 'ctrl+enter'
        Gone 'task-sheet'
        $found = Agent search 'Made by the UI test'
        if (@($found).Count -lt 1) { throw 'the new work item is not in the store' }
    }

    Step 'drag a card to another lane' {
        Ui drag 'card-WEB-5' 'lane-In Progress' --dwell-ms 400 | Out-Null
        Start-Sleep -Seconds 1
        $task = Agent show WEB-5
        if ($task.status -ne 'doing') { throw "WEB-5 is '$($task.status)' after the drag" }
        Shot 'board-after-drag'
    }

    Step 'agent changes show in the app' {
        Agent add WEB 'Added by an agent' --status todo | Out-Null
        Wait 'Added by an agent' 5000
    }

    Step 'list layout' {
        Click 'layout-menu'
        Click 'List'
        Wait 'list-layout'
        Shot 'list'
        Click 'layout-menu'
        Click 'Kanban'
        Wait 'board'
    }

    Step 'modules and labels' {
        Keys 'ctrl+3'
        Wait 'modules-page'
        Shot 'modules'
        Keys 'ctrl+4'
        Wait 'labels-page'
        Shot 'labels'
    }

    Step 'search palette' {
        Keys 'ctrl+k'
        Wait 'search-palette'
        Ui send-keys 'launch' --via send-input | Out-Null
        Start-Sleep -Milliseconds 600
        Shot 'search'
        Keys 'esc'
        Gone 'search-palette'
    }

    Step 'theme editor' {
        Keys 'ctrl+shift+t'
        Wait 'theme-editor'
        Shot 'theme-editor' -Screen
        Keys 'esc'
        Gone 'theme-editor'
    }

    Step 'icon picker' {
        Keys 'ctrl+alt+i'
        Wait 'icon-picker'
        Shot 'icon-picker' -Screen
        Keys 'esc'
        Gone 'icon-picker'
    }

    Step 'project settings' {
        Click 'menu-project'
        Click 'command-project-settings'
        Wait 'project-settings'
        Shot 'project-settings' -Screen
        Keys 'esc'
        Gone 'project-settings'
    }

    Step 'manage projects' {
        Keys 'ctrl+alt+p'
        Wait 'manage-projects'
        Shot 'manage-projects' -Screen
        Keys 'esc'
        Gone 'manage-projects'
    }

    Step 'project list' {
        Keys 'ctrl+p'
        Wait 'project-list'
        Shot 'project-list' -Screen
        Keys 'esc'
        Gone 'project-list'
    }

    Step 'new project' {
        Keys 'ctrl+shift+n'
        Wait 'new-project-name'
        Type 'new-project-name' 'Garden'
        Shot 'new-project'
        Click 'new-project-create'
        Wait 'spacebar-project-GAR'
        $projects = Agent projects
        if (-not (@($projects) | Where-Object { $_.key -eq 'GAR' })) { throw 'GAR is not in the store' }
        Shot 'new-project-created'
    }

    Step 'settings window' {
        Click 'menu-file'
        Click 'command-settings'
        $script:main = $script:appId
        $script:appId = 'OpenBoard Settings'
        try {
            Wait 'settings-window' 15000
            foreach ($tab in 'general', 'appearance', 'sidebar', 'board', 'data', 'icon') {
                Click "settings-tab-$tab"
                Start-Sleep -Milliseconds 500
                Shot "settings-$tab"
            }
            Click 'settings-tab-general'
        } finally {
            $script:appId = $script:main
        }
    }

    Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
    Get-Process OpenBoard -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1
}

if ($script:failures.Count -gt 0) {
    Write-Host "`n$($script:failures.Count) step(s) failed:`n  $($script:failures -join "`n  ")"
    exit 1
}
Write-Host "`nAll UI steps passed."
