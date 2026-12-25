// Verification d'integrite des fichiers.
//
// Chemin rapide : WebCrypto natif (crypto.subtle) — 10 a 50 fois plus rapide que CryptoJS
// et asynchrone (le hachage d'un fichier de 512 Mo ne gele plus le thread UI).
// crypto.subtle n'existe qu'en contexte securise (https / localhost) : sinon, repli CryptoJS
// pour ne pas casser un deploiement en http simple (reseau local...).
//
// NB interop : un byte[] C# traverse le JS interop JSON sous forme de chaine BASE64 ; la
// normalisation _asBytes garantit que l'on hache toujours les OCTETS du fichier, jamais la
// representation base64 (les deux cotes emetteur/recepteur utilisent la meme fonction, donc
// la valeur comparee reste coherente a l'echelle d'une meme version deployee).

const _useSubtle = !!(window.crypto && window.crypto.subtle && (window.isSecureContext !== false));

const _asBytes = (input) => {
    if (input instanceof ArrayBuffer) return new Uint8Array(input);
    if (ArrayBuffer.isView(input)) return new Uint8Array(input.buffer, input.byteOffset, input.byteLength);
    if (typeof input === 'string') {
        const bin = atob(input);
        const bytes = new Uint8Array(bin.length);
        for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
        return bytes;
    }
    throw new TypeError('crypto-js-inner: type d\u2019entree non pris en charge: ' + typeof input);
};

const _toHex = (arrayBuffer) => {
    const view = new DataView(arrayBuffer);
    let hex = '';
    for (let i = 0; i < view.byteLength; i++) {
        const byte = view.getUint8(i);
        if (byte < 16) hex += '0';
        hex += byte.toString(16);
    }
    return hex;
};

const _digest = async (algorithm, bytes) => _toHex(await crypto.subtle.digest(algorithm, bytes));

// --- texte (UTF-8) ---

window.GetTextMD5 = (input) => CryptoJS.MD5(input).toString();

window.GetTextSHA1 = async (input) => {
    const bytes = new TextEncoder().encode(input);
    if (_useSubtle) return _digest('SHA-1', bytes);
    return CryptoJS.SHA1(CryptoJS.lib.WordArray.create(bytes)).toString();
};

window.GetTextSHA256 = async (input) => {
    const bytes = new TextEncoder().encode(input);
    if (_useSubtle) return _digest('SHA-256', bytes);
    return CryptoJS.SHA256(CryptoJS.lib.WordArray.create(bytes)).toString();
};

// --- fichier (byte[] C# -> base64 -> octets normalises) ---

window.GetFileMD5 = async (input) => {
    const bytes = _asBytes(input);
    return CryptoJS.MD5(CryptoJS.lib.WordArray.create(bytes)).toString();
};

window.GetFileSHA1 = async (input) => {
    const bytes = _asBytes(input);
    if (_useSubtle) return _digest('SHA-1', bytes);
    return CryptoJS.SHA1(CryptoJS.lib.WordArray.create(bytes)).toString();
};

window.GetFileSHA256 = async (input) => {
    const bytes = _asBytes(input);
    if (_useSubtle) return _digest('SHA-256', bytes);
    return CryptoJS.SHA256(CryptoJS.lib.WordArray.create(bytes)).toString();
};

window.GetFileSHA512 = async (input) => {
    const bytes = _asBytes(input);
    if (_useSubtle) return _digest('SHA-512', bytes);
    return CryptoJS.SHA512(CryptoJS.lib.WordArray.create(bytes)).toString();
};

// HMAC reste sur CryptoJS : crypto-js n'exige pas de cle ici et aucun appelant C# ne l'utilise.
window.GetFileHMAC = (input) => {
    const bytes = _asBytes(input);
    return CryptoJS.HMAC(bytes).toString();
};
