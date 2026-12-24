mergeInto(LibraryManager.library, {
  $DiceboundLssIdentity: {
    next: 1,
    pending: {},
    key: null
  },

  DiceboundLssStartProof__deps: ["$DiceboundLssIdentity"],
  DiceboundLssStartProof: function (challenge) {
    var state = DiceboundLssIdentity;
    var nonce = UTF8ToString(challenge);
    if (!window.isSecureContext || !window.crypto || !window.crypto.subtle || nonce.length !== 44) return 0;
    var ticket = state.next++;
    state.pending[ticket] = null;

    var algorithm = { name: "RSASSA-PKCS1-v1_5", hash: "SHA-256" };
    var storageKey = "dicebound.lss.profile.v1";
    function importKey(jwk) {
      return window.crypto.subtle.importKey("jwk", jwk, algorithm, false, ["sign"]).then(function (key) {
        return { key: key, modulus: jwk.n };
      });
    }
    function loadKey() {
      var saved = window.localStorage.getItem(storageKey);
      if (saved) return importKey(JSON.parse(saved));
      var parameters = Object.assign({ modulusLength: 2048, publicExponent: new Uint8Array([1, 0, 1]) }, algorithm);
      return window.crypto.subtle.generateKey(parameters, true, ["sign", "verify"]).then(function (pair) {
        return window.crypto.subtle.exportKey("jwk", pair.privateKey).then(function (jwk) {
          var existing = window.localStorage.getItem(storageKey);
          if (existing) return importKey(JSON.parse(existing));
          window.localStorage.setItem(storageKey, JSON.stringify(jwk));
          return importKey(jwk);
        });
      });
    }
    if (!state.key) state.key = Promise.resolve().then(loadKey).catch(function (error) {
      state.key = null;
      throw error;
    });
    state.key.then(function (identity) {
      var data = new TextEncoder().encode("Dicebound LSS player identity v1:" + nonce);
      return window.crypto.subtle.sign(algorithm.name, identity.key, data).then(function (signature) {
        var binary = Array.from(new Uint8Array(signature), function (b) { return String.fromCharCode(b); }).join("");
        var modulus = identity.modulus.replace(/-/g, "+").replace(/_/g, "/");
        while (modulus.length % 4) modulus += "=";
        if (ticket in state.pending) state.pending[ticket] = modulus + ":" + window.btoa(binary);
      });
    }).catch(function () {
      if (ticket in state.pending) state.pending[ticket] = "";
    });
    return ticket;
  },

  DiceboundLssTakeProof__deps: ["$DiceboundLssIdentity"],
  DiceboundLssTakeProof: function (ticket) {
    var state = DiceboundLssIdentity;
    if (!(ticket in state.pending) || state.pending[ticket] === null) return 0;
    var result = state.pending[ticket];
    delete state.pending[ticket];
    var size = lengthBytesUTF8(result) + 1;
    var pointer = _malloc(size);
    stringToUTF8(result, pointer, size);
    return pointer;
  },

  DiceboundLssCancelProof__deps: ["$DiceboundLssIdentity"],
  DiceboundLssCancelProof: function (ticket) {
    delete DiceboundLssIdentity.pending[ticket];
  },

  DiceboundLssFreeProof: function (pointer) {
    _free(pointer);
  }
});
