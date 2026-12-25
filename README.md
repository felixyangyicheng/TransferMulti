# TransfertMulti

Transfert de fichiers P2P (WebRTC avec repli SignalR) — Blazor WASM + ASP.NET Core sur **.NET 11**.

## Preparation du poste

```powershell
dotnet tool restore   # codegraph (analyse de graphe/MCP), version epinglee via dotnet-tools.json
```

## Documentation

- [docs/OPTIMISATIONS.md](docs/OPTIMISATIONS.md) — journal des optimisations .NET 11,
  decisions evaluees (AOT, WASM threads, BootstrapBlazor 11) et exclusion Defender pour
  les postes Windows (verrous transitoires sur `obj/`).

## Construction

```powershell
dotnet build TransferMulti.sln   # CI stricte: 0 avertissement = erreur
dotnet test TransferMulti.sln
```
