using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection; // extension AddMessagePackProtocol (IHubProtocolProvider)
using Microsoft.JSInterop;
using System.Collections.Concurrent;
using System.Text.Json;
using TransferMulti.wasm.Enums;
using TransferMulti.wasm.Models;
using TransferMulti.wasm.Services;

namespace TransferMulti.wasm.Pages
{
    public partial class FileTransferReceiver : IDisposable
    {
        [Parameter]
        public int RoomId { get; set; }

        private bool _initialized;
        private ConnectionTypeEnum _connectionType = ConnectionTypeEnum.None;
        private DateTime _lastProgressRenderUtc = DateTime.MinValue;
        private static readonly TimeSpan ProgressRenderInterval = TimeSpan.FromMilliseconds(150);

        private HubConnection _hub = null!;
        private WebRtcSignalingChannel _channel = null!;
        private readonly ConcurrentDictionary<string, FileTransferInfo> _files = new();

        [Inject]
        private ILogger<FileTransferReceiver> Logger { get; set; } = null!;

        protected override async Task OnParametersSetAsync()
        {
            await base.OnParametersSetAsync();

            if (_initialized)
            {
                return;
            }

            _initialized = true;
            Logger.LogInformation("准备初始化接收端模块，房间号: {RoomId}", RoomId);
            _streamReceivedFiles = Configuration.GetValue<bool>("StreamReceivedFiles");
            _jsProgressIntervalBytes = Configuration.GetValue("Transport:JsProgressIntervalBytes", 2 * 1024 * 1024);

            _hub = new HubConnectionBuilder()
                .WithUrl($"{Configuration["TransferMulti.srv"]}/file-transfer-hub")
                .AddMessagePackProtocol()
                .Build();

            // Signalisation WebRTC delegatee au canal partage (receveur) ; les evenements
            // de fichiers restent propres a la page.
            _channel = new WebRtcSignalingChannel(
                _hub, JSRuntime, Configuration["StunServer"] ?? string.Empty, WebRtcRole.Receiver, Logger)
            {
                RoomId = RoomId,
                // Le receveur ne recoit que des blocs : seule la cadence de progression sert ici.
                JsInitTransportOptions = new { progressIntervalBytes = _jsProgressIntervalBytes },
            };
            _channel.PeerConnected += OnPeerConnected;
            _channel.FileMetadataArrived += OnReceiveFileInfo;
            _channel.FileDataArrived += OnFileReceivingAsync;
            _channel.FileReceiveComplete += OnFileReceived;
            _channel.ChunkStreamedProgress += OnFileChunkStreamedAsync;
            _channel.StreamVerificationArrived += OnFileStreamVerifiedAsync;

            _hub.On("ReceiveSwitchConnectionType", async () =>
            {
                _connectionType = ConnectionTypeEnum.ServiceRelay;
                Logger.LogInformation("发送方已切换到服务端中继模式");
                await InvokeAsync(StateHasChanged);
            });

            _hub.On<string, string>("ReceiveFileInfo", async (fileId, fileInfo) =>
            {
                await OnReceiveFileInfo(fileId, fileInfo);
            });

            _hub.On<string, byte[]>("ReceiveFile", async (fileId, buffer) =>
            {
                await OnFileReceivingAsync(buffer, fileId);
            });

            _hub.On<string>("ReceiveFileSent", async fileId =>
            {
                await OnFileReceived(fileId);
            });

            await _channel.StartAsync();

            var result = await _hub.InvokeAsync<string>("JoinConversation", RoomId);
            if (result != "ok")
            {
                Logger.LogWarning("加入房间失败: {Reason}", result);
                await Dialog.ShowMessageBoxAsync("Avertissement", result, yesText: "Confirmer");
                NavigationManager.NavigateTo("/file-transfer");
            }
        }

        private void OnPeerConnected()
        {
            if (_connectionType == ConnectionTypeEnum.ServiceRelay)
            {
                return;
            }

            _connectionType = ConnectionTypeEnum.WebRTC;
            _ = InvokeAsync(StateHasChanged);
        }

        private bool _streamReceivedFiles;
        private bool _diskStreamOn;
        private int _jsProgressIntervalBytes = 2 * 1024 * 1024;

        /// <summary>Le clic utilisateur obtient l'activation necessaire au picker de dossier;
        /// ensuite chaque fichier recoit un handle sans geste supplementaire.</summary>
        private async Task EnableDiskStreamAsync()
        {
            try
            {
                _diskStreamOn = await JSRuntime.InvokeAsync<bool>("pickSaveDirectory");
            }
            catch (Exception ex) when (ex is JSException or OperationCanceledException)
            {
                Logger.LogWarning(ex, "Selection du dossier d'enregistrement impossible");
                _diskStreamOn = false;
            }

            await InvokeAsync(StateHasChanged);
        }

        private async Task OnReceiveFileInfo(string fileId, string fileInfo)
        {
            var metadata = JsonSerializer.Deserialize<FileMetadata>(fileInfo);
            if (metadata is null)
            {
                return;
            }

            // Tenter le flux disque (dossier choisi prealablement) ; echec => voie memoire.
            var streamed = false;
            if (_streamReceivedFiles && _diskStreamOn)
            {
                try
                {
                    streamed = await JSRuntime.InvokeAsync<bool>("openFileStream", fileId, metadata.FileName);
                }
                catch (Exception ex) when (ex is JSException or OperationCanceledException)
                {
                    Logger.LogWarning(ex, "Ouverture du flux disque impossible pour {FileName}", metadata.FileName);
                }
            }

            // 预先分配精确大小的 byte[]，避免 List<byte> 的扩容开销
            var file = new FileTransferInfo
            {
                Id = metadata.Id,
                FileName = metadata.FileName,
                FileSize = metadata.FileSize,
                SHA1 = metadata.SHA1,
                FileContext = streamed ? null : (metadata.FileSize > 0 ? new byte[(int)metadata.FileSize] : []),
                ReceivedBytes = 0,
                StreamedToDisk = streamed,
                State = FileTransferStateEnum.Sending
            };

            _files[fileId] = file;
            Logger.LogInformation(streamed
                ? "Réception en flux disque: {FileName} ({FileSize} bytes)"
                : "开始接收文件: {FileName} ({FileSize} bytes)", metadata.FileName, metadata.FileSize);
            await InvokeAsync(StateHasChanged);
        }

        private async Task OnFileReceivingAsync(byte[] buffer, string fileId)
        {
            if (!_files.TryGetValue(fileId, out var file) || file.State != FileTransferStateEnum.Sending)
            {
                return;
            }

            // Voie relais en mode flux : le bloc part sur disque via le JS, il n'est jamais
            // empile dans le tas WASM (FileContext reste null).
            if (file.StreamedToDisk)
            {
                try
                {
                    await JSRuntime.InvokeVoidAsync("streamFileChunkB64", fileId, buffer);
                }
                catch (Exception ex) when (ex is JSException or OperationCanceledException)
                {
                    Logger.LogWarning(ex, "Échec d'ecriture en flux pour {FileName}", file.FileName);
                    file.State = FileTransferStateEnum.Fail;
                    file.Message = "Échec d'ecriture sur disque.";
                    await InvokeAsync(StateHasChanged);
                    return;
                }

                file.ReceivedBytes += buffer.Length;
                file.TransferProgress = file.FileSize == 0
                    ? 100
                    : (double)file.ReceivedBytes / file.FileSize * 100;

                var streamedNow = DateTime.UtcNow;
                if (streamedNow - _lastProgressRenderUtc >= ProgressRenderInterval)
                {
                    _lastProgressRenderUtc = streamedNow;
                    await InvokeAsync(StateHasChanged);
                }

                return;
            }

            lock (file.LockObject)
            {
                Buffer.BlockCopy(buffer, 0, file.FileContext!, (int)file.ReceivedBytes, buffer.Length);
                file.ReceivedBytes += buffer.Length;
                file.TransferProgress = file.FileSize == 0
                    ? 100
                    : (double)file.ReceivedBytes / file.FileSize * 100;
            }

            // Re-render cadence: 1 rendu / 150 ms pendant la reception (le rendu final a 100 %
            // est toujours emis par OnFileReceived). Sans cadence, chaque chunk declenchait un
            // cycle de rendu complet de la page.
            var now = DateTime.UtcNow;
            if (now - _lastProgressRenderUtc >= ProgressRenderInterval)
            {
                _lastProgressRenderUtc = now;
                await InvokeAsync(StateHasChanged);
            }
        }

        private async Task OnFileReceived(string fileId)
        {
            if (!_files.TryGetValue(fileId, out var file) || file.State != FileTransferStateEnum.Sending)
            {
                return;
            }

            // Relais + flux : la cloture/hachage n'a pas encore eu lieu (pas de message
            // fileSent JS cote relais) ; on la declenche ici.
            if (file.StreamedToDisk)
            {
                string? hash = null;
                try
                {
                    hash = await JSRuntime.InvokeAsync<string?>("closeAndHashStream", fileId);
                }
                catch (Exception ex) when (ex is JSException or OperationCanceledException)
                {
                    Logger.LogWarning(ex, "Fermeture du flux impossible pour {FileName}", file.FileName);
                }

                ApplyStreamVerification(file, hash);
                await InvokeAsync(StateHasChanged);
                return;
            }

            Logger.LogInformation("文件接收完成，校验哈希: {FileName}", file.FileName);
            var sha1 = await HashServiceFactory.Create(HashTypeEnum.SHA1).ComputeHashAsync(file.FileContext!, false);
            file.Succeed = file.SHA1 == sha1;
            file.Message = file.Succeed ? "" : "Échec de la vérification du fichier";
            file.State = FileTransferStateEnum.Sent;
            file.TransferProgress = 100;

            if (file.Succeed)
            {
                Logger.LogInformation("文件校验成功: {FileName}", file.FileName);
            }
            else
            {
                Logger.LogWarning("文件校验失败: {FileName}", file.FileName);
            }

            await InvokeAsync(StateHasChanged);
        }

        private Task OnFileChunkStreamedAsync(string fileId, long receivedBytes)
        {
            if (_files.TryGetValue(fileId, out var file) && file.State == FileTransferStateEnum.Sending)
            {
                file.ReceivedBytes = receivedBytes;
                file.TransferProgress = file.FileSize == 0
                    ? 100
                    : (double)receivedBytes / file.FileSize * 100;
                _ = InvokeAsync(StateHasChanged);
            }

            return Task.CompletedTask;
        }

        private Task OnFileStreamVerifiedAsync(string fileId, string? sha1)
        {
            if (_files.TryGetValue(fileId, out var file) && file.State == FileTransferStateEnum.Sending)
            {
                ApplyStreamVerification(file, sha1);
                _ = InvokeAsync(StateHasChanged);
            }

            return Task.CompletedTask;
        }

        private void ApplyStreamVerification(FileTransferInfo file, string? sha1)
        {
            file.Succeed = sha1 is not null && string.Equals(sha1, file.SHA1, StringComparison.OrdinalIgnoreCase);
            file.Message = file.Succeed ? "Enregistre sur disque" : "Échec de la vérification (flux disque)";
            file.State = FileTransferStateEnum.Sent;
            file.TransferProgress = 100;
            if (file.Succeed)
            {
                Logger.LogInformation("Flux disque verifie: {FileName}", file.FileName);
            }
            else
            {
                Logger.LogWarning("Flux disque non verifie: {FileName}", file.FileName);
            }
        }

        private async Task DownloadFileAsync(string fileName)
        {
            var file = _files.Values.FirstOrDefault(x => x.FileName == fileName);
            if (file is not null)
            {
                if (file.StreamedToDisk)
                {
                    await Dialog.ShowMessageBoxAsync("Deja enregistre", $"Le fichier «{fileName}» a ete ecrit directement dans le dossier choisi.");
                    return;
                }

                try
                {
                    await JSRuntime.InvokeVoidAsync("saveToFileWithBufferAndName", fileName, file.FileContext!);
                }
                catch (JSException ex)
                {
                    Logger.LogWarning(ex, "Échec du téléchargement JS de {FileName}", fileName);
                    await Dialog.ShowMessageBoxAsync("Échec du téléchargement", $"Le fichier «{fileName}» n'a pas pu être sauvegardé.", yesText: "Confirmer");
                }
            }
        }

        public void Dispose()
        {
            _channel?.Dispose();

            if (_hub is not null)
            {
                _ = _hub.DisposeAsync();
            }
        }
    }
}
