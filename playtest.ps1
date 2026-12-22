# Runs everything needed to test CozyTitle alone: the server in its own window, and the test friend in this one.
# Nothing leaves this PC. The data is kept in the "data" folder, which git ignores; delete it to start from nothing.
Set-Location $PSScriptRoot

dotnet build CozyTitle.Server --nologo -v quiet
if ($LASTEXITCODE -eq 0) { dotnet build CozyTitle.TestFriend --nologo -v quiet }
if ($LASTEXITCODE -ne 0) { Write-Host 'The build failed; see above.'; exit 1 }

function Test-Server { try { (Invoke-WebRequest 'http://127.0.0.1:5210/' -TimeoutSec 2).Content -eq 'CozyTitle server' } catch { $false } }

if (-not (Test-Server)) {
    Start-Process pwsh -WorkingDirectory $PSScriptRoot -ArgumentList '-NoExit', '-Command',
        "`$Host.UI.RawUI.WindowTitle = 'CozyTitle server'; dotnet run --no-build --project CozyTitle.Server"
    foreach ($i in 1..20) { if (Test-Server) { break }; Start-Sleep -Milliseconds 500 }
    if (-not (Test-Server)) { Write-Host 'The server did not start. Its window says why.'; exit 1 }
}
Write-Host 'The server is running in its own window. Ctrl+C there stops it; the up arrow and Enter start it again.'
dotnet run --no-build --project CozyTitle.TestFriend
