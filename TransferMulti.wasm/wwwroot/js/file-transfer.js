let dotNetHelper;
let stunServer;
let localConnection = null;
let remoteConnection = null;

const dataChannels = {};
const readyToSendKey = "ReadyToSend:";
const fileSent = "FileSent";
const channelLabelPrefix = "file:";
const bootstrapChannelId = "bootstrap";
// 256 Ko par bloc (les DataChannel SCTP fragmentent en interne depuis les navigateurs
// modernes) : aligne sur la taille du relais SignalR et divise par 16 le nombre
// de frame/envoi par rapport aux anciens blocs de 16 Ko.
// Valeurs par defaut, surchargeables par l'appel C# initialization(..., transportOptions)
// (section « Transport » des appsettings du client).
let CHUNK_SIZE = 256 * 1024;
let MAX_BUFFERED_AMOUNT = CHUNK_SIZE * 4;   // contre-pression a ~1 Mo en attente
let PROGRESS_REPORT_INTERVAL = 2 * 1024 * 1024; // rapport FileSending: 1 x / 2 Mo (et final)
const SEND_INTERVAL = 10;

async function initialization(dotNetHelperValue, stunServerValue, transportOptions) {
    dotNetHelper = dotNetHelperValue;
    stunServer = stunServerValue;
    if (transportOptions) {
        if (transportOptions.chunkBytes > 0) {
            CHUNK_SIZE = transportOptions.chunkBytes;
        }
        if (transportOptions.maxBufferedBytes > 0) {
            MAX_BUFFERED_AMOUNT = transportOptions.maxBufferedBytes;
        }
        if (transportOptions.progressIntervalBytes > 0) {
            PROGRESS_REPORT_INTERVAL = transportOptions.progressIntervalBytes;
        }
    }
}

function configurePeerConnection(connection) {
    connection.onicecandidate = event => {
        if (event.candidate) {
            dotNetHelper.invokeMethodAsync("SendIceCandidateToServer", JSON.stringify(event.candidate));
        }
    };

    connection.onconnectionstatechange = () => {
        if (connection.connectionState === "connected") {
            dotNetHelper.invokeMethodAsync("WebRtcConnectionEstablished");
        }
    };
}

async function createSenderConnection() {
    const config = { iceServers: [{ urls: stunServer }] };
    localConnection = new RTCPeerConnection(config);
    configurePeerConnection(localConnection);
    createBootstrapDataChannel();

    const offer = await localConnection.createOffer();
    await localConnection.setLocalDescription(offer);
    await dotNetHelper.invokeMethodAsync("SendOfferToServer", JSON.stringify(offer));
}

async function receiveAnswer(answer) {
    const answerObj = JSON.parse(answer);
    await localConnection.setRemoteDescription({
        type: answerObj.type,
        sdp: answerObj.sdp
    });
}

async function createReceiverConnection(offer) {
    const config = { iceServers: [{ urls: stunServer }] };
    remoteConnection = new RTCPeerConnection(config);
    configurePeerConnection(remoteConnection);

    remoteConnection.ondatachannel = event => {
        registerIncomingChannel(event.channel);
    };

    const offerObj = JSON.parse(offer);
    await remoteConnection.setRemoteDescription({
        type: offerObj.type,
        sdp: offerObj.sdp
    });

    const answer = await remoteConnection.createAnswer();
    await remoteConnection.setLocalDescription(answer);
    await dotNetHelper.invokeMethodAsync("SendAnswerToServer", JSON.stringify(answer));
}

function registerIncomingChannel(channel) {
    const fileId = getFileIdFromLabel(channel.label);

    if (fileId === bootstrapChannelId) {
        return;
    }

    channel.binaryType = "arraybuffer";
    dataChannels[fileId] = channel;

    channel.onmessage = event => receiveFileData(event, fileId);
    channel.onclose = () => delete dataChannels[fileId];
}

function getOrCreateDataChannel(fileId) {
    if (dataChannels[fileId]) {
        return dataChannels[fileId];
    }

    if (!localConnection) {
        throw new Error("La connexion WebRTC côté émetteur n'est pas prête.");
    }

    // Un DataChannel par fichier : on obtient donc plusieurs flux indépendants,
    // tout en gardant un seul RTCPeerConnection entre les deux clients.
    const channel = localConnection.createDataChannel(`${channelLabelPrefix}${fileId}`, { ordered: true });
    channel.binaryType = "arraybuffer";
    channel.onclose = () => delete dataChannels[fileId];
    dataChannels[fileId] = channel;
    return channel;
}

function createBootstrapDataChannel() {
    if (!localConnection) {
        return;
    }

    // Ce canal vide force la négociation SCTP dès la première offre.
    // Les vrais canaux de fichiers peuvent ensuite être ouverts sans renégociation.
    const channel = localConnection.createDataChannel(`${channelLabelPrefix}${bootstrapChannelId}`, { ordered: true });
    channel.onclose = () => { };
}

function getFileIdFromLabel(label) {
    return label.startsWith(channelLabelPrefix)
        ? label.substring(channelLabelPrefix.length)
        : label;
}

function waitForChannelToOpen(channel) {
    if (channel.readyState === "open") {
        return Promise.resolve();
    }

    return new Promise((resolve, reject) => {
        const onOpen = () => {
            cleanup();
            resolve();
        };

        const onError = error => {
            cleanup();
            reject(error);
        };

        const cleanup = () => {
            channel.removeEventListener("open", onOpen);
            channel.removeEventListener("error", onError);
        };

        channel.addEventListener("open", onOpen, { once: true });
        channel.addEventListener("error", onError, { once: true });
    });
}

async function sendFile(fileId, fileInfo, fileArray) {
    const channel = getOrCreateDataChannel(fileId);
    await waitForChannelToOpen(channel);

    channel.send(readyToSendKey + fileInfo);
    await sendFileDataChunks(channel, fileId, bytesFromInterop(fileArray));
    channel.send(fileSent);
    await dotNetHelper.invokeMethodAsync("FileSent", fileId);
}

// Un byte[] C# traverse l'interop JSON sous forme de chaine BASE64 : new Uint8Array(string)
// produisait un tableau VIDE (ToIndex(dans une chaine) = 0) => la voie WebRTC envoyait des
// fichiers de 0 octet sans erreur visible. Normalisation identique a crypto-js-inner.js.
function bytesFromInterop(value) {
    if (value instanceof ArrayBuffer) {
        return new Uint8Array(value);
    }
    if (ArrayBuffer.isView(value)) {
        return new Uint8Array(value.buffer, value.byteOffset, value.byteLength);
    }
    if (typeof value === "string") {
        const bin = atob(value);
        const bytes = new Uint8Array(bin.length);
        for (let i = 0; i < bin.length; i++) {
            bytes[i] = bin.charCodeAt(i);
        }
        return bytes;
    }
    throw new TypeError("file-transfer: type de charge binaire non pris en charge: " + typeof value);
}

async function sendFileDataChunks(channel, fileId, byteArray) {
    let lastReportedBytes = 0;
    for (let offset = 0; offset < byteArray.length; offset += CHUNK_SIZE) {
        while (channel.bufferedAmount > MAX_BUFFERED_AMOUNT) {
            await delay(SEND_INTERVAL);
        }

        const nextOffset = Math.min(offset + CHUNK_SIZE, byteArray.length);
        const chunk = byteArray.slice(offset, nextOffset);
        channel.send(chunk);

        // Progression cadencee: 1 aller-retour JS->C# par ~2 Mo au lieu d'un par bloc
        // (512 Mo = 250 rapports au lieu de 32 000; le rapport final est garanti).
        if (nextOffset - lastReportedBytes >= PROGRESS_REPORT_INTERVAL || nextOffset === byteArray.length) {
            lastReportedBytes = nextOffset;
            await dotNetHelper.invokeMethodAsync("FileSending", fileId, byteArray.length - nextOffset);
        }
    }
}

function receiveFileData(event, fileId) {
    const receivedData = event.data;
    if (typeof receivedData === "string") {
        if (receivedData.startsWith(readyToSendKey)) {
            const fileInfo = receivedData.substring(readyToSendKey.length);
            dotNetHelper.invokeMethodAsync("FileInfoReceived", fileId, fileInfo);
        } else if (receivedData === fileSent) {
            if (streamers[fileId]) {
                // Fin de fichier en mode flux: fermeture + re-hachage depuis le disque,
                // entierement en JS (le resultat revient par FileStreamVerified).
                window.closeAndHashStream(fileId)
                    .then(hash => dotNetHelper.invokeMethodAsync("FileStreamVerified", fileId, hash))
                    .catch(() => dotNetHelper.invokeMethodAsync("FileStreamVerified", fileId, null));
                return;
            }
            dotNetHelper.invokeMethodAsync("FileReceivedWithWebRTC", fileId);
        }

        return;
    }

    const buffer = receivedData instanceof ArrayBuffer
        ? new Uint8Array(receivedData)
        : new Uint8Array(receivedData);

    // En mode flux, le bloc est ecrit directement sur disque depuis le DataChannel:
    // il ne traverse jamais l'interop C# (ni copie base64, ni tas WASM).
    if (streamers[fileId]) {
        handleStreamedChunk(fileId, buffer);
        return;
    }

    dotNetHelper.invokeMethodAsync("FileReceivingWithWebRTC", buffer, fileId);
}

function receiveIceCandidate(candidate) {
    const candidateObj = JSON.parse(candidate);
    const iceCandidate = new RTCIceCandidate({
        candidate: candidateObj.candidate,
        sdpMid: candidateObj.sdpMid,
        sdpMLineIndex: candidateObj.sdpMLineIndex
    });

    const targetConnection = localConnection ?? remoteConnection;
    if (targetConnection) {
        targetConnection.addIceCandidate(iceCandidate).catch(console.error);
    }
}

function delay(ms) {
    return new Promise(resolve => setTimeout(resolve, ms));
}

function saveToFileWithBufferAndName(fileName, buffer) {
    // Meme normalisation: sans decode, le Blob contenait le TEXTE base64 au lieu des octets.
    const blob = new Blob([bytesFromInterop(buffer)], { type: "application/octet-stream" });
    const link = document.createElement("a");
    link.href = URL.createObjectURL(blob);
    link.download = fileName;
    link.click();
    URL.revokeObjectURL(link.href);
}

// ---- ecriture en flux sur disque (File System Access API) ----
// Sans flux, le recepteur empile jusqu'a 3 fichiers de 512 Mo en tas WASM. Avec flux, les
// blocs WebRTC sont ecrits DIRECTEMENT en JS (aucun passage par C#) et les blocs du relais
// traversent l'interop sans jamais etre accumules. Le picker exige une activation utilisateur:
// c'est le clic sur « Enregistrer dans un dossier » (pickSaveDirectory) qui l'obtient UNE fois;
// les fichiers suivants reutilisent le handle sans geste supplementaire. Sans API (Firefox,
// Safari, http simple) ou sans choix d'abord, chaque appel retourne false: voie memoire inchangee.
const streamers = {};
let saveDirHandle = null;

window.pickSaveDirectory = async function () {
    if (typeof window.showDirectoryPicker !== "function") {
        return false;
    }
    try {
        saveDirHandle = await window.showDirectoryPicker({ mode: "readwrite" });
        return true;
    } catch (error) {
        return false;
    }
};

window.isStreamDirPicked = () => saveDirHandle !== null;

window.openFileStream = async function (fileId, fileName) {
    if (!saveDirHandle || streamers[fileId]) {
        return false;
    }
    try {
        // createWritable() tronque le fichier existant par defaut (keepExistingData:false).
        const handle = await saveDirHandle.getFileHandle(fileName, { create: true });
        const writable = await handle.createWritable();
        streamers[fileId] = {
            handle,
            writable,
            writer: writable.getWriter(),
            receivedBytes: 0,
            lastReported: 0,
            writeChain: Promise.resolve(),
            writeError: null,
        };
        return true;
    } catch (error) {
        return false;
    }
};

// Bloc WebRTC recu: ecriture binaire directe + progression cadencee vers C#.
function handleStreamedChunk(fileId, uint8) {
    const s = streamers[fileId];
    s.writeChain = s.writeChain
        .then(() => s.writer.write(uint8))
        .catch(error => { s.writeError = String(error && error.message ? error.message : error); });
    s.receivedBytes += uint8.byteLength;
    if (s.receivedBytes - s.lastReported >= PROGRESS_REPORT_INTERVAL || s.writeError) {
        s.lastReported = s.receivedBytes;
        dotNetHelper.invokeMethodAsync("FileChunkStreamed", fileId, s.receivedBytes);
    }
}

// Bloc arrivant par le relais C# (chunkB64 = byte[] marshalle en base64).
window.streamFileChunkB64 = async function (fileId, chunkB64) {
    const s = streamers[fileId];
    if (!s) {
        return false;
    }
    const bytes = bytesFromInterop(chunkB64);
    s.writeChain = s.writeChain
        .then(() => s.writer.write(bytes))
        .catch(error => { s.writeError = String(error && error.message ? error.message : error); });
    await s.writeChain;
    return true;
};

// Ferme le flux et re-hache le fichier depuis le disque (WebCrypto natif, 1 seule montee
// en memoire ponctuelle). Retourne le SHA-1 hex minuscule, ou null si le flux a echoue.
window.closeAndHashStream = async function (fileId) {
    const s = streamers[fileId];
    if (!s) {
        return null;
    }
    delete streamers[fileId];
    await s.writeChain;
    if (s.writeError) {
        try { await s.writer.close(); } catch (ignored) { }
        return null;
    }
    try {
        await s.writer.close();
        const file = await s.handle.getFile();
        const digest = await window.crypto.subtle.digest("SHA-1", await file.arrayBuffer());
        const view = new Uint8Array(digest);
        let hex = "";
        for (let i = 0; i < view.length; i++) {
            const byte = view[i];
            if (byte < 16) hex += "0";
            hex += byte.toString(16);
        }
        return hex;
    } catch (error) {
        return null;
    }
};

// Cas particulier: fichier de 0 octet (aucun bloc binaire emis) => fermer et hacher quand meme.
window.closeEmptyStream = async function (fileId) {
    return await window.closeAndHashStream(fileId);
};

window.disposeFileStream = async function (fileId) {
    const s = streamers[fileId];
    if (!s) {
        return;
    }
    delete streamers[fileId];
    try { await s.writer.abort(); } catch (ignored) { }
};
