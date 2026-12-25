using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection; // extension AddMessagePackProtocol (IHubProtocolProvider)
using Microsoft.JSInterop;
using System.Collections.Concurrent;
using System.Text.Json;
using QRCoder;
using TransferMulti.wasm.Enums;
using TransferMulti.wasm.Models;
using TransferMulti.wasm.Services;

namespace TransferMulti.wasm.Pages
{
    public partial class FileTransferSender : IDisposable
    {
        // Defauts de la section « Transport » des appsettings (les valeurs de configuration
        // prennent le dessus si presentes).
        private const int DefaultMaxParallelTransfers = 3;   // 3 workers paralleles
        private const int DefaultRelayChunkBytes = 256 * 1024;   // relais SignalR (etalon: 16KB historiquement)
        private const int DefaultUiRefreshEveryChunks = 8;       // 1 rendu / 8 blocs (~2 Mo)
        private const long MaxBrowserFileSize = 512_000L * 1000;
        private const int DefaultReadBufferBytes = 64 * 1024;    // lecture fichier navigateur
        private const int DefaultWebRtcChunkBytes = 256 * 1024;  // bloc DataChannel (fragmentation SCTP)
        private const int DefaultJsMaxBufferedBytes = 1024 * 1024; // contre-pression DataChannel
        private const int DefaultJsProgressIntervalBytes = 2 * 1024 * 1024; // rapport FileSending

        private int _maxParallelTransfers = DefaultMaxParallelTransfers;
        private int _relayChunkBytes = DefaultRelayChunkBytes;
        private int _uiRefreshEveryChunks = DefaultUiRefreshEveryChunks;
        private int _readBufferBytes = DefaultReadBufferBytes;
        private int _webrtcChunkBytes = DefaultWebRtcChunkBytes;
        private int _jsMaxBufferedBytes = DefaultJsMaxBufferedBytes;
        private int _jsProgressIntervalBytes = DefaultJsProgressIntervalBytes;

        private bool _isLoading;
        private int _roomId;
        private string _loadingMessage = "";
        private string _qrValue = "";
        private bool _isReceiverJoined;
        private ConnectionTypeEnum _connectionType = ConnectionTypeEnum.None;

        private HubConnection _hub = null!;
        private WebRtcSignalingChannel _channel = null!;
        private readonly ConcurrentDictionary<string, FileTransferInfo> _files = new();
        private readonly CancellationTokenSource _transferCts = new();
        private ParallelFileTransferQueue _transferQueue = null!;

        [Inject]
        private ILogger<FileTransferSender> Logger { get; set; } = null!;

        protected ElementReference UploadElement { get; set; }
        protected InputFile? inputFile { get; set; }

        protected override async Task OnInitializedAsync()
        {
            await base.OnInitializedAsync();
            Logger.LogInformation("准备初始化发送端房间...");
            ReadTransportSettings();

            _hub = new HubConnectionBuilder()
                .WithUrl($"{Configuration["TransferMulti.srv"]}/file-transfer-hub")
                .WithAutomaticReconnect()
                .AddMessagePackProtocol()
                .Build();

            // La signalisation WebRTC (ICE/Offer/Answer + module JS) est deleguee au canal partage.
            _channel = new WebRtcSignalingChannel(
                _hub, JSRuntime, Configuration["StunServer"] ?? string.Empty, WebRtcRole.Sender, Logger)
            {
                JsInitTransportOptions = new
                {
                    chunkBytes = _webrtcChunkBytes,
                    maxBufferedBytes = _jsMaxBufferedBytes,
                    progressIntervalBytes = _jsProgressIntervalBytes,
                },
            };
            _channel.PeerConnected += OnPeerConnected;
            _channel.SendProgress += OnSendProgressAsync;
            _channel.SendComplete += OnSendCompleteAsync;

            _hub.On<int>("ReceiverJoined", async _ =>
            {
                Logger.LogInformation("接收方已加入房间 {RoomId}", _roomId);
                _isReceiverJoined = true;
                await InvokeAsync(StateHasChanged);
                await _channel.StartSenderNegotiationAsync();
            });

            await _channel.StartAsync();

            _roomId = await _channel.Hub.InvokeAsync<int>("CreateConversation");
            _channel.RoomId = _roomId;
            _qrValue = $"{NavigationManager.BaseUri}file-transfer/receiver/{_roomId}";
            RefreshQrImage();

            _transferQueue = new ParallelFileTransferQueue(_files, _maxParallelTransfers);
            StartQueueWorkers();
            Logger.LogInformation("等待接收方加入，房间号: {RoomId}", _roomId);
        }

        private void ReadTransportSettings()
        {
            _maxParallelTransfers = Configuration.GetValue("Transport:MaxParallelTransfers", DefaultMaxParallelTransfers);
            _relayChunkBytes = Configuration.GetValue("Transport:RelayChunkBytes", DefaultRelayChunkBytes);
            _uiRefreshEveryChunks = Configuration.GetValue("Transport:UiRefreshEveryChunks", DefaultUiRefreshEveryChunks);
            _readBufferBytes = Configuration.GetValue("Transport:ReadBufferBytes", DefaultReadBufferBytes);
            _webrtcChunkBytes = Configuration.GetValue("Transport:WebRtcChunkBytes", DefaultWebRtcChunkBytes);
            _jsMaxBufferedBytes = Configuration.GetValue("Transport:JsMaxBufferedBytes", DefaultJsMaxBufferedBytes);
            _jsProgressIntervalBytes = Configuration.GetValue("Transport:JsProgressIntervalBytes", DefaultJsProgressIntervalBytes);
        }

        private string? _qrImageBase64;

        // Genererait le QR d'invitation locallement (QRCoder, zero dependance JS) : le composant
        // <QRCode> de BootstrapBlazor a ete retire de la pile UI.
        private void RefreshQrImage()
        {
            _qrImageBase64 = null;
            if (string.IsNullOrEmpty(_qrValue))
            {
                return;
            }

            try
            {
                // API one-shot de QRCoder 1.10 (sans objet intermediaire a liberer).
                var png = PngByteQRCodeHelper.GetQRCode(_qrValue, QRCodeGenerator.ECCLevel.M, 10);
                _qrImageBase64 = "data:image/png;base64," + Convert.ToBase64String(png);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Échec de la génération du QR code de la salle {RoomId}", _roomId);
            }
        }

        private void StartQueueWorkers()
        {
            // 页面初始化后立即启动固定数量的 worker，后续文件只需要加入队列即可。
            _transferQueue.Start(
                TransferFileAsync,
                () => InvokeAsync(StateHasChanged),
                _transferCts.Token);
        }

        private async Task TransferFileAsync(FileTransferInfo file, CancellationToken cancellationToken)
        {
            // 队列负责并发控制；这里根据当前连接类型选择真正的传输通道。
            switch (_connectionType)
            {
                case ConnectionTypeEnum.WebRTC:
                    await SendFileWithWebRtcAsync(file);
                    return;
                case ConnectionTypeEnum.ServiceRelay:
                    await SendFileWithSignalRAsync(file, cancellationToken);
                    return;
                default:
                    file.State = FileTransferStateEnum.Fail;
                    file.Message = "Aucun canal de transfert n'est disponible.";
                    await InvokeAsync(StateHasChanged);
                    return;
            }
        }

        private async Task SendFileWithWebRtcAsync(FileTransferInfo file)
        {
            // 控制消息只发送元数据；文件内容通过 file.Id 对应的独立 DataChannel 发送。
            try
            {
                await JSRuntime.InvokeVoidAsync(
                    "sendFile",
                    file.Id,
                    CreateFileMetadataPayload(file),
                    file.FileContext!);
            }
            catch (JSException ex)
            {
                // L'envoi WebRTC echoue : on marque le fichier en echec puis on relance pour que
                // la file (ParallelFileTransferQueue) poursuive avec les fichiers suivants.
                Logger.LogWarning(ex, "Échec de l'envoi WebRTC de {FileName}", file.FileName);
                file.State = FileTransferStateEnum.Fail;
                file.Message = "Échec de l'envoi WebRTC.";
                throw;
            }
        }

        private async Task SendFileWithSignalRAsync(FileTransferInfo file, CancellationToken cancellationToken)
        {
            await _hub.InvokeAsync("SendFileInfo", _roomId, file.Id, CreateFileMetadataPayload(file));

            var fileSize = file.FileContext!.Length;
            var totalBytesSent = 0L;
            var chunkIndex = 0;
            for (var offset = 0; offset < fileSize; offset += _relayChunkBytes)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var remainingBytes = fileSize - offset;
                var chunkToSend = (int)Math.Min(_relayChunkBytes, remainingBytes);
                var chunk = new byte[chunkToSend];
                Buffer.BlockCopy(file.FileContext, offset, chunk, 0, chunkToSend);

                await _hub.InvokeAsync("SendFile", _roomId, file.Id, chunk);

                totalBytesSent += chunkToSend;
                file.TransferProgress = fileSize == 0
                    ? 100
                    : (double)totalBytesSent / fileSize * 100;

                // Le rendu de progres et la cession du thread UI sont cadences (1 sur 8 blocs) ;
                // le rendu final a 100 % est emis en sortie de boucle. Les timers du navigateur
                // ayant une granularity bien superieure a 1 ms, chaque chunk attendait bien plus.
                if (++chunkIndex % _uiRefreshEveryChunks == 0)
                {
                    await InvokeAsync(StateHasChanged);
                    await Task.Delay(1, cancellationToken);
                }
            }

            await _hub.InvokeAsync("SendFileSent", _roomId, file.Id);
            file.State = FileTransferStateEnum.Sent;
            file.TransferProgress = 100;
            await InvokeAsync(StateHasChanged);
        }

        protected async Task OnChange(InputFileChangeEventArgs e)
        {
            await LoadingAsync("Traitement des fichiers en cours...");

            try
            {
                var selectedFiles = e.GetMultipleFiles(e.FileCount);
                var namesInBatch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var readTasks = new List<Task<FileTransferInfo?>>();

                foreach (var browserFile in selectedFiles)
                {
                    if (_files.Values.Any(x => string.Equals(x.FileName, browserFile.Name, StringComparison.OrdinalIgnoreCase))
                        || !namesInBatch.Add(browserFile.Name))
                    {
                        Snackbar.Add($"Le fichier {browserFile.Name} est deja present dans la liste.", Severity.Warning);
                        continue;
                    }

                    readTasks.Add(ReadBrowserFileAsync(browserFile));
                }

                var files = await Task.WhenAll(readTasks);
                foreach (var file in files.Where(static x => x is not null))
                {
                    _files.TryAdd(file!.Id, file);
                }

                await InvokeAsync(StateHasChanged);
            }
            finally
            {
                await LoadingCompletedAsync();
            }
        }

        private async Task<FileTransferInfo?> ReadBrowserFileAsync(IBrowserFile browserFile)
        {
            if (browserFile is null)
            {
                return null;
            }

            var fileSize = browserFile.Size;
            var file = new FileTransferInfo
            {
                Id = Guid.NewGuid().ToString(),
                FileName = browserFile.Name,
                FileSize = fileSize,
                UploadProgress = 0
            };

            // 预分配精确大小的 byte[]，避免 List<byte> 的扩容开销
            var fileBuffer = new byte[(int)fileSize];
            var totalRead = 0L;
            var readChunkCount = 0;
            await using var stream = browserFile.OpenReadStream(MaxBrowserFileSize);

            while (totalRead < fileSize)
            {
                var bytesRead = await stream.ReadAsync(fileBuffer, (int)totalRead,
                    (int)Math.Min(_readBufferBytes, fileSize - totalRead));
                if (bytesRead == 0) break;

                totalRead += bytesRead;
                file.UploadProgress = fileSize == 0 ? 100 : totalRead * 100d / fileSize;
                // Lecture par tampons de 64 Ko : rendu de progression cadence a ~2 Mo
                // (une lecture complete de 512 Mo couterait sinon 8000 cycles de rendu).
                if (++readChunkCount % 32 == 0)
                {
                    await InvokeAsync(StateHasChanged);
                }
            }

            await InvokeAsync(StateHasChanged);

            file.FileContext = fileBuffer;
            file.SHA1 = await HashServiceFactory.Create(HashTypeEnum.SHA1).ComputeHashAsync(fileBuffer, false);
            return file;
        }

        private void OnPeerConnected()
        {
            // WebRTC 连接建立后，队列仍然负责限制同时活跃的文件数量。
            if (_connectionType == ConnectionTypeEnum.ServiceRelay)
            {
                return;
            }

            _connectionType = ConnectionTypeEnum.WebRTC;
            _ = InvokeAsync(StateHasChanged);
        }

        private Task OnSendProgressAsync(string fileId, int remainingBytes)
        {
            if (!_files.TryGetValue(fileId, out var file) || file.State != FileTransferStateEnum.Sending)
            {
                return Task.CompletedTask;
            }

            file.TransferProgress = file.FileSize == 0
                ? 100
                : (double)(file.FileSize - remainingBytes) / file.FileSize * 100;

            return InvokeAsync(StateHasChanged);
        }

        private Task OnSendCompleteAsync(string fileId)
        {
            if (!_files.TryGetValue(fileId, out var file) || file.State != FileTransferStateEnum.Sending)
            {
                return Task.CompletedTask;
            }

            file.State = FileTransferStateEnum.Sent;
            file.TransferProgress = 100;
            Logger.LogInformation("文件发送完成: {FileName}", file.FileName);
            return InvokeAsync(StateHasChanged);
        }

        public async Task EnableServiceRelay()
        {
            _connectionType = ConnectionTypeEnum.ServiceRelay;
            Logger.LogInformation("切换到服务端中继模式");
            var result = await _hub.InvokeAsync<string>("SwitchConnectionType", _roomId);
            Logger.LogDebug("SwitchConnectionType 响应: {Result}", result);
            await InvokeAsync(StateHasChanged);
        }

        private async Task SendFileAsync(string fileName)
        {
            var file = _files.Values.FirstOrDefault(x => x.FileName == fileName);
            if (file is null)
            {
                return;
            }

            QueueFile(file);
            await InvokeAsync(StateHasChanged);
        }

        private async Task SendAllFilesAsync()
        {
            // 批量发送时只是把所有可发送文件入队，worker 会自动按 3 个一组并行处理。
            _transferQueue.QueueFiles(_files.Values.OrderBy(x => x.FileName));
            await InvokeAsync(StateHasChanged);
        }

        private void QueueFile(FileTransferInfo file)
        {
            // 单个文件发送也复用同一个队列，保证不会绕过并发上限。
            _transferQueue.QueueFile(file);
        }

        private static string CreateFileMetadataPayload(FileTransferInfo file)
        {
            return JsonSerializer.Serialize(new FileMetadata
            {
                Id = file.Id,
                FileName = file.FileName,
                FileSize = file.FileSize,
                SHA1 = file.SHA1
            });
        }

        private async Task LoadingAsync(string message)
        {
            _isLoading = true;
            _loadingMessage = message;
            await InvokeAsync(StateHasChanged);
        }

        private async Task LoadingCompletedAsync()
        {
            _isLoading = false;
            _loadingMessage = "";
            await InvokeAsync(StateHasChanged);
        }

        public void Dispose()
        {
            _transferCts.Cancel();
            _transferCts.Dispose();
            _channel?.Dispose();

            if (_hub is not null)
            {
                _ = _hub.DisposeAsync();
            }
        }
    }
}
