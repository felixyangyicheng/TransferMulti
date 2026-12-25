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
const CHUNK_SIZE = 256 * 1024;
const MAX_BUFFERED_AMOUNT = CHUNK_SIZE * 4;   // contre-pression a ~1 Mo en attente
const PROGRESS_REPORT_INTERVAL = 2 * 1024 * 1024; // rapport FileSending: 1 x / 2 Mo (et final)
const SEND_INTERVAL = 10;

async function initialization(dotNetHelperValue, stunServerValue) {
    dotNetHelper = dotNetHelperValue;
    stunServer = stunServerValue;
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
            dotNetHelper.invokeMethodAsync("FileReceivedWithWebRTC", fileId);
        }

        return;
    }

    const buffer = receivedData instanceof ArrayBuffer
        ? new Uint8Array(receivedData)
        : new Uint8Array(receivedData);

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
