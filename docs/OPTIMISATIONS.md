# Optimisations — TransferMulti (.NET 11)

Document de suivi des optimisations realisees lors de la mise a niveau .NET 11
(voir `git log`) et des decisions evaluatees mais gardees en reserve.

## Registre des items traites

| # | Sujet | Commit |
|---|-------|--------|
| 0 | Migration TFM net11.0 + paquets Microsoft 11.0.1 + images Docker 11.0-alpine | `c82cd17` |
| 1 | SDK epingle (`global.json`, rollForward latestFeature) | `97c4948` |
| 2 | Faute d'orthographe `appsettings.Developement.json` (config DEBUG silencieusement videe) | `3f205bd` |
| 3 | Versions Densen epinglees (suppression du joker `*`, racine de l'audit NU1902) | `5b16365` |
| 4 | Code mort supprime (WeatherForecast, MemoryMonitorService, TransferLogger) | `dca8671` |
| 5 | Namespace `OnTransfert.srv.Hubs` -> `TransferMulti.srv.Hubs` | `a4f1113` |
| 6 | `Microsoft.AspNetCore.OpenApi` redondant retire (Swashbuckle seul) | `52f4b1f` |
| 7 | `BootstrapBlazor.Components` sorti du global using (risque CS0104) | `aab0a93` |
| 8 | Purge de 5 paquets inutilises + Swashbuckle 11.0.1 (corrige NU1903 OpenApi) | `185ba1e` |
| 9 | Course corrigee dans le test de limite de parallelisme | `192d714` |
| 10 | Bumps mineurs (JiuLing, ZXingBlazor, Reactor, pile de tests) | `d29c951` |
| 11 | 42 avertissements d'analyseurs elimines (BL0016/BL0010/BL0012/CS86xx/CS0618) | `df18be6` |
| 12 | Build strict : `TreatWarningsAsErrors` + `NuGetAudit all/low` | `fc72316` |
| 13 | Endpoint `/health` + pipeline blue/green branche dessus (rollback systematique avant) | `898ae19` |
| 14 | docker-compose repare (`TransfertMulti.srv` -> `TransferMulti.srv`, ports 443 fantomes, healthcheck) | `8c47fc8` |
| 15 | Audits lents/sans effet hors du Dockerfile (la restauration stricte suffit) | `3113388` |
| 16 | Detection de port Docker fiabilisee (`--filter publish=`, plus de `grep -w`) | `cf764d1` |
| 17 | MudBlazor 9.17.0 (`ShowMessageBox` -> `ShowMessageBoxAsync`) | `8a8c4ea` |
| 18 | Image serveur publiee Release + ReadyToRun linux-musl-x64 (avant: Debug!) | `5aff368` |
| 19 | CodeGraph MCP + manifeste d'outil local epingle | `4db866c` |
| 20 | (cette documentation + runbook Defender) | `d56d2e6` |
| 21 | Purge de 7 restes de l'ancien decoupage/reprise (FileChunkService, FileCheckpointService, TransferCheckpoint, FileChunkInfo, HashAndSalt, SignTypeEnum, PlatformEnum) | `02727e3` |
| 22 | Etape « Unit Tests » dans Jenkins: les tests tournent enfin en CI (SDK 11 conteneurise) | `3631cba` |
| 23 | Couches Docker recalées (csproj puis restore) + contexte racine: l'image herite de Directory.Build.props et global.json | `cb62950` |
| 24 | Hub: jointie atomique par verrou de salle, OnDisconnectedAsync, expiration purgee a la jointure + 3 tests (25/25) | `8d40b87` |
| 25 | Pipeline client WASM: image Caddy (pre-compression, repli SPA, cache immutable cible), etape Jenkins, service compose, refs orphelines index.html et cles appsettings mortes retirees | `8325dfc`, `05629bc` |

## Deuxieme passe: optimisations de performance mesurees

| # | Sujet | Commit | Mesure |
|---|-------|--------|--------|
| 26 | Suppression de Densen.Extensions et de toute sa chaine (OpenXml, Xml, Newtonsoft, CodePages…) | `fb2f882` | _framework 7,4 -> 5,6 MB brotli (−25 %) |
| 27 | Borne explicite MaximumReceiveMessageSize SignalR (1 Mo) — le defaut .NET 11 est « illimite » (sonde), protection memoire serveur | `0ced318` | — |
| 28 | Hachage SHA-1/SHA-256 via crypto.subtle natif (repli CryptoJS hors contexte securise), plus de blocage UI sur les gros fichiers | `078e15e` | 10-50x annonce vs CryptoJS, a valider au navigateur |
| 29 | Protocole MessagePack sur le relais SignalR (byte[] binaires, fini le base64) — API v11: AddMessagePackProtocol des deux cotes | `654e1dd` | −33 % de volume sur les payloads de fichier |
| 30 | Convergence UI: BootstrapBlazor + ZXingBlazor + pages demo supprimes; <QRCode> remplace par QRCoder; enregistrements HttpClient morts retirés; CSS bouton MAJ autonome; CDN Font Awesome retire | `030c385` | _framework 5,6 -> 5,0 MB; _content 3,2 -> 1,8 MB; total 1re charge −36 % vs etat d'origine |
| 31 | Cadencement des rendus de progression (envoi 1/8 blocs, lecture 1/32 tampons, reception 150 ms) | `399c52f` | −87 % de cycles de rendu pendant les transferts |

## Troisieme passe: transport, architecture, tests, AOT

| # | Sujet | Commit | Effet |
|---|-------|--------|-------|
| 33 | Voie WebRTC: **correction du bug des charges base64** (`new Uint8Array(chaine)` = tableau VIDE => fichiers de 0 octet par DataChannel!) + `bytesFromInterop`, blocs 16->256 Ko, progression 1 x / 2 Mo | `9e61bd5` | voie P2P finalmente fonctionnelle; −94 % d'appels interop |
| 34 | Scanner QR monte a la demande (`@if (Scanning)`, Init en OnAfterRenderAsync, garde camera refusee) | `a5b9f52` | ni canvas ni CSS du composant au chargement |
| 35 | Extraction `WebRtcSignalingChannel`: signalisation ICE/Offer/Answer + callbacks JSInvokable communs emetteur/receveur | `cc26654` | fin de la duplication; un seul endroit de reglage |
| 36 | Tests des contrats JS<->C# (hash + canal) et `node --check` des JS en CI | `c67cd3a` | suite 25 -> 36 tests |
| 37 | Variante Native AOT (Dockerfile.aot alpine, `AOT Trial` Jenkins non bloquant, NoWarn IL2026 documente) | `be94701` | mesure de promotion sur l'agent |
| 38 | (journal 3e passe + bilan wasm AOT/GC) | `ccdb47c`, `430ef8d` | wasm AOT mesure: +112 % de taille => reste optionnel |
| 39 | Reception en flux disque (File System Access API, dossier choisi par clic; repli memoire integral) | `7262906` | memoire recepteur O(fichier)->O(chunk) |
| 40 | Externalisation config: section « Rooms » (TTL + plage d'ids) et « Transport » (parcours C# + JS via initialization) | `c2b95d3` | reglable sans recompiler |
| 41 | AOT serveur debara (NoWarn IL2104/IL3053 quand PublishAot) + smoke local binaire AOT: /health 200, negotiate MessagePack 200 | `8899ebd` | preuve runtime AOT obtenue hors agent |
| 42 | Contrat de hachage JS + normalisation base64 en test node (6 vecteurs + API flux) execute en CI | `17b3f75` | JS sous test reel, pas seulement --check |
| 43 | RoomRegistry singleton injectionne (etat des salles hors du hub, options IOptions, test d'atomicite 8 concurrents, fin des hacks reflexion dans les tests) | `ad82628` | 39/39 tests; hub -108 lignes |

## Evalues, volontairement non appliques

### ~~BootstrapBlazor 10 -> 11~~ — sans objet
La pile BootstrapBlazor complete a ete **supprimee** (etape 30) au profit de MudBlazor seul,
rendant caduque l'attente d'une build Densen/BB compatible v11.

### Native AOT cote serveur — OUTILLE (etape 37), promotion en attente de smoke test
`TransferMulti.srv/Dockerfile.aot` (RID linux-musl-x64, clang/lld apk, alpine:3.22 runtime,
InvariantGlobalization) est compile a chaque pipeline par l'etape « AOT Trial » (build + taille
+ duree, image supprimee immediatement, `catchError`). Cross-OS impossible depuis Windows
(constate), donc la mesure vient de l'agent. Promouvoir = remplacer la publication R2R du Dockerfile
principal par celui de Dockerfile.aot apres validation manuelle (health + transfert relais).
MessagePack est cote non-trim-safe (IL2026 ignore): nos arguments de hub sont des primitifs,
seuls des types complexes transités par le hub necessiteraient du source generation STJ.

**Preuves locales obtenues (win-x64 AOT, le SDK embarque sa toolchain)**: la compilation
echouait uniquement sur les avertissements d'assemblage IL2104/IL3053 (Swashbuckle.SwaggerGen
et MessagePack) amplifies par TreatWarningsAsErrors; un NoWarn conditionnel
(`'$(PublishAot)'=='true'`) les neutralise et le publish AOT reussi en politique stricte
(~54 s). Execution reelle du binaire: `GET /health -> 200 Healthy` et `POST
/file-transfer-hub/negotiate -> 200` (negociation SignalR avec protocole MessagePack
operationnelle sur nos payloads primitifs); premier probe reussi < 2 s apres demarrage
(cold start tres court). Binaire self-contained: 22,6 MB. Le NoWarn conditionnel s'applique
egalement a la compilation musl de l'agent; la promotion (Dockerfile.aot -> image depliee)
attend toujours le smoke test complet (transfert relais bout en bout) avec cette image.

### WASM `WasmEnableThreads=true`
Compile sans erreur en Release mais necessite des en-tetes COOP/COEP chez l'hebergeur
statique du WASM et une revue des callbacks JS interop (`IJSRuntime` est tres present:
WebRTC, hashing). A reconsiderer seulement si le chiffrement/hashing devient un goulet d'etranglement.

### Convergence des piles UI — FAITE (etape 30)
MudBlazor est desormais la seule pile UI; le QR d'invitation est genere par QRCoder (50 Ko).
Reste eventuel a arbitrer cote produit: supprimer la dependance Bootstrap (classes `btn`
residuelles dans UpdateAvailableDetector, remplacees par du CSS maison) — termine.

### Performance — file d'attente restante (mesures requirent navigateur ou agent)
- `RunAOTCompilation` WASM: **MESURE** (workload `wasm-tools` installee via invocation elevee
  UAC; publication Windows reussie): build 480 s, bundle _framework **5,0 -> 10,6 MB brotli
  (+112 %)** dont 7,2 MB pour `dotnet.native.wasm.br`. La regle de decision (< +80 % de taille)
  est depassee => **AOT reste desactive**, opt-in par `-p:RunAOTCompilation=true`. Un outil de
  transfert dont les boucles chaudes sont reseau + JS ne doit pas tripler son premier
  chargement; a re-echantillonner seulement si un bench navigateur prouve >= 30 % de gain.
- `GarbageMode`: `-p:GarbageMode=dynamic` compile et se publie sans erreur (verifie); le mode
  est applique au demarrage du runtime mono, donc mesurable uniquement au navigateur. Le mode
  dynamique etant deja le defaut mono (.NET 8+), le vrai levier a tester est `monolithic`.
- Reception > ~200 Mo: streaming File System Access API (memoire O(fichier) -> O(chunk)).
- Native AOT serveur: attend un agent Linux (ReadyToRun en place).

## Postes de travail Windows : exclusion Defender (C15)

Les builds ont echoue ~15 fois dans la journee avec
`The process cannot access the file ... because it is being used by another process`
(Defender Real-Time Protection verrouillant `obj\Debug\net11.0\*.json`/`*.dll` le temps
de l'analyse). Exclusion a appliquer **une fois en tant qu'administrateur** :

```powershell
Add-MpPreference -ExclusionPath 'D:\source\TransferMulti'
# ou plus cible : -ExclusionProcess 'dotnet.exe' (moins sur)
```

Sans admin, le contournement acceptable est un reessai simple du build : l'incident
est transitoire (fenetre d'analyse de quelques centaines de ms).

## Commandes utiles (apres checkout)

```powershell
dotnet tool restore          # codegraph 0.8.0 (local, epingle)
codegraph index --solution TransferMulti.sln   # ou: dotnet codegraph index ...
dotnet build TransferMulti.sln    # 0 avertissement attendu (TreatWarningsAsErrors)
dotnet test TransferMulti.sln
```
