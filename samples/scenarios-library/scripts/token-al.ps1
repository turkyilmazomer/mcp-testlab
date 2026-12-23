# sentinel.yaml içindeki curl yerine kullanılabilecek PowerShell örneği. Ekrana yalnızca token'ı yazmalıdır.
#   command: powershell
#   args: [-NoProfile, -ExecutionPolicy, Bypass, -File, scripts/token-al.ps1, -User, U1002]
param([Parameter(Mandatory)][string] $User)
$ErrorActionPreference = 'Stop'
$token = Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:5199/fixture/token?user=$User"
[Console]::Out.Write($token)
