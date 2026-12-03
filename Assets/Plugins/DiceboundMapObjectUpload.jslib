mergeInto(LibraryManager.library, {
  PickDiceboundMapObjectPng__deps: ['$FS'],
  PickDiceboundMapObjectPng: function (receiverPtr, maxBytes) {
    var receiver = UTF8ToString(receiverPtr);
    var picker = document.createElement('input');
    picker.type = 'file';
    picker.accept = 'image/png,.png';
    picker.style.display = 'none';
    document.body.appendChild(picker);

    var reply = function (fileName) {
      Module['SendMessage'](receiver, 'ReceiveBrowserMapObjectPng', fileName);
    };
    picker.addEventListener('cancel', function () { picker.remove(); }, { once: true });
    picker.addEventListener('change', function () {
      var file = picker.files[0];
      picker.remove();
      if (!file) return;
      if (file.size === 0 || file.size > maxBytes) {
        reply('');
        return;
      }
      file.arrayBuffer().then(function (buffer) {
        FS.writeFile('/tmp/dicebound-map-object.png', new Uint8Array(buffer));
        reply(file.name);
      }).catch(function () { reply(''); });
    }, { once: true });
    picker.click();
  },

  SyncDiceboundMapObjectCatalog__deps: ['$FS'],
  SyncDiceboundMapObjectCatalog: function () {
    FS.syncfs(false, function (error) {
      if (error) console.warn('[Dicebound] Could not store the map object catalog.', error);
    });
  }
});
