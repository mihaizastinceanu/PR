# Lab 4: run once (as admin) on the broker's laptop so other computers can reach the brokers.
#   powershell -ExecutionPolicy Bypass -File Lab4\allow_lan.ps1          (add)
#   powershell -ExecutionPolicy Bypass -File Lab4\allow_lan.ps1 -Remove  (undo)
param([switch]$Remove, [int]$HttpPort = 8080, [int]$GrpcPort = 50051)

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $argList = "-ExecutionPolicy Bypass -NoExit -File `"$PSCommandPath`" -HttpPort $HttpPort -GrpcPort $GrpcPort"
    if ($Remove) { $argList += " -Remove" }
    Start-Process powershell -Verb RunAs -ArgumentList $argList
    exit
}

if ($Remove) {
    netsh http delete urlacl url=http://+:$HttpPort/
    netsh advfirewall firewall delete rule name="PR Lab4 HTTP $HttpPort"
    netsh advfirewall firewall delete rule name="PR Lab4 gRPC $GrpcPort"
    Write-Host "Removed."
    exit
}

# HttpListener may listen on every network card (http://+:port/) without admin rights.
netsh http add urlacl url=http://+:$HttpPort/ user="$env:USERDOMAIN\$env:USERNAME"
# Let other computers in (a phone hotspot is often a "Public" network, so: any profile).
netsh advfirewall firewall add rule name="PR Lab4 HTTP $HttpPort" dir=in action=allow protocol=TCP localport=$HttpPort profile=any
netsh advfirewall firewall add rule name="PR Lab4 gRPC $GrpcPort" dir=in action=allow protocol=TCP localport=$GrpcPort profile=any
Write-Host "Done. Start the brokers; they print this computer's IP addresses."
