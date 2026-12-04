$CodexTrayRuntime = "win-x64"
$CodexTrayTargetFramework = "net10.0-windows"

function Invoke-CodexTrayPublish {
    param(
        [Parameter(Mandatory = $true)]
        [string]$RepoRoot,

        [Parameter(Mandatory = $true)]
        [string]$ProjectPath,

        [Parameter(Mandatory = $true)]
        [string]$OutputPath,

        [string]$Title = "CodexTray publish started.",

        [switch]$Clean
    )

    Write-Host $Title
    Write-Host "Project: $ProjectPath"
    Write-Host "Output:  $OutputPath"
    if ($Clean -and (Test-Path -LiteralPath $OutputPath)) {
        Get-ChildItem -LiteralPath $OutputPath -Force |
            Where-Object { $_.Name -notin @("settings.json", "settings.last-good.json", "cursor-usage-cache.json", "cursor-usage-cache.json.gz", "codex-usage-cache.json.gz") -and $_.Name -notlike "settings.damaged-*.json" } |
            ForEach-Object { Remove-PathWithRetry $_.FullName }
        Write-Host "Cleaned previous publish output and preserved settings and usage cache files."
    }

    Push-Location $RepoRoot
    try {
        dotnet publish $ProjectPath -c Release -f $CodexTrayTargetFramework -r $CodexTrayRuntime -p:PublishSingleFile=true -p:SelfContained=false -o $OutputPath
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish failed with exit code $LASTEXITCODE."
        }

        Remove-PublishDebugSymbols $OutputPath
    }
    finally {
        Pop-Location
    }
}

function Remove-PublishDebugSymbols {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    Get-ChildItem -LiteralPath $Path -Filter "*.pdb" -File -ErrorAction SilentlyContinue |
        Remove-Item -Force
}

function Remove-PathWithRetry {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    for ($attempt = 1; $attempt -le 10; $attempt++) {
        try {
            Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
            return
        }
        catch {
            if ($attempt -eq 10) {
                throw
            }

            Start-Sleep -Milliseconds 500
        }
    }
}

function Stop-CodexTrayApp {
    param(
        [Parameter(Mandatory = $true)]
        [string]$AppPath
    )

    $targetPath = [IO.Path]::GetFullPath($AppPath)
    $processes = foreach ($appProcessName in @("CodexTray", "CodexTray.App")) {
        Get-Process -Name $appProcessName -ErrorAction SilentlyContinue
    }
    if (-not $processes) {
        Write-Host "No running CodexTray process found."
        return
    }

    foreach ($process in $processes) {
        if (-not [string]::Equals($process.Path, $targetPath, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Another CodexTray installation is running (PID $($process.Id)). Close it before starting this preview."
        }
    }

    foreach ($process in $processes) {
        Write-Host "Stopping process $($process.Id): $($process.Path)"
        Stop-Process -Id $process.Id -Force -ErrorAction Stop
        Wait-Process -Id $process.Id -ErrorAction SilentlyContinue
        Write-Host "Process $($process.Id) stopped."
    }
}

function Start-CodexTrayApp {
    param(
        [Parameter(Mandatory = $true)]
        [string]$AppPath
    )

    if (-not (Test-Path -LiteralPath $AppPath)) {
        throw "Published executable not found: $AppPath"
    }

    $process = Start-Process -FilePath $AppPath -WindowStyle Hidden -PassThru
    Write-Host ""
    Write-Host "Started CodexTray."
    Write-Host "Process: $($process.Id)"
    Write-Host "Path:    $AppPath"
}

function Wait-BeforeExit {
    param(
        [switch]$NoPause
    )

    if ($NoPause) {
        return
    }

    Write-Host ""
    Write-Host "Press any key to close this window..."
    [Console]::ReadKey($true) | Out-Null
}
