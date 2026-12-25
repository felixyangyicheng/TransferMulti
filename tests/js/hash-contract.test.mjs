// Contrat de hachage JS verrouille par vecteurs connus (SHA-1/SHA-256 de "abc").
// Execute dans l'agent CI (etape node) : `node tests/js/hash-contract.test.mjs`.
// Le script du client est charge dans un contexte vm avec un environnement web
// minimal (webcrypto de Node fournit crypto.subtle reel).
import { readFileSync } from "node:fs";
import { webcrypto } from "node:crypto";
import vm from "node:vm";
import assert from "node:assert/strict";

const SHA1_ABC = "a9993e364706816aba3e25717850c26c9cd0d89d";
const SHA256_ABC = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

const sandbox = {
    window: {},
    console,
    crypto: webcrypto,
    // Globaux attendus par le script client: un contexte vm n'herite pas des globaux du host.
    TextEncoder,
    atob: globalThis.atob,
};
sandbox.window.crypto = webcrypto;
sandbox.window.isSecureContext = true;

vm.createContext(sandbox);
vm.runInContext(
    readFileSync("TransferMulti.wasm/wwwroot/js/crypto-js-inner.js", "utf8"),
    sandbox,
    { filename: "crypto-js-inner.js" },
);

const { GetTextSHA1, GetFileSHA1, GetTextSHA256, GetFileSHA256 } = sandbox.window;
for (const fn of [GetTextSHA1, GetFileSHA1, GetTextSHA256, GetFileSHA256]) {
    assert.equal(typeof fn, "function", "la fonction doit etre exposee sur window");
}

// Le byte[] C# traverse l'interop en base64 : GetFileXxx DOIT hacher les octets decodes.
assert.equal(await GetTextSHA1("abc"), SHA1_ABC, "GetTextSHA1");
assert.equal(await GetFileSHA1(Buffer.from("abc").toString("base64")), SHA1_ABC, "GetFileSHA1(base64)");
assert.equal(await GetTextSHA256("abc"), SHA256_ABC, "GetTextSHA256");
assert.equal(await GetFileSHA256(Buffer.from("abc").toString("base64")), SHA256_ABC, "GetFileSHA256(base64)");

// Chaines vides : vecteurs publies.
assert.equal(await GetTextSHA1(""), "da39a3ee5e6b4b0d3255bfef95601890afd80709", "GetTextSHA1 vide");
assert.equal(await GetTextSHA256(""), "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", "GetTextSHA256 vide");

// ---- file-transfer.js : normalisation byte[] C# (base64) -> octets (etape WebRTC) ----
// bytesFromInterop est une fonction de haut niveau d'un script classique => globale du
// contexte. Sans elle, new Uint8Array(chaine) produisait un tableau VIDE (fichiers 0 octet).
const senderStub = { invokeMethodAsync: async () => { } };
const sandbox2 = {
    console,
    crypto: webcrypto,
    TextEncoder,
    atob: globalThis.atob,
};
sandbox2.window = sandbox2;
sandbox2.dotNetHelper = senderStub;
sandbox2.document = { getElementById: () => null, createElement: () => ({ style: {} }) };
vm.createContext(sandbox2);
vm.runInContext(
    readFileSync("TransferMulti.wasm/wwwroot/js/file-transfer.js", "utf8"),
    sandbox2,
    { filename: "file-transfer.js" },
);
const decoded = sandbox2.bytesFromInterop(Buffer.from("abc").toString("base64"));
// Attention: instanceof/isView inter-contextes vm echouent (mondes distincts) => test nominal.
assert.equal(decoded?.constructor?.name, "Uint8Array", "le base64 doit devenir une vue binaire");
assert.equal(decoded.length, 3, "3 octets, pas 0 et pas la longueur du texte base64");
assert.deepEqual([...decoded], [97, 98, 99]);
// le module doit exposer l'API de flux disque utilisee par la page receptrice
for (const fn of ["pickSaveDirectory", "openFileStream", "streamFileChunkB64", "closeAndHashStream", "disposeFileStream"]) {
    assert.equal(typeof sandbox2.window[fn], "function", `window.${fn} doit exister`);
}

console.log("OK : contrat de hachage JS (6 vecteurs) + normalisation base64 WebRTC");
