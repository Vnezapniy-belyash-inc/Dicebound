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


  PickDiceboundTokenPortrait: function (callback, maxBytes) {
    var picker = document.createElement('input');
    picker.type = 'file';
    picker.accept = 'image/png,image/jpeg,.png,.jpg,.jpeg';
    picker.style.display = 'none';
    document.body.appendChild(picker);

    var reply = function (pointer, length) {
      {{{ makeDynCall('vii', 'callback') }}}(pointer, length);
    };
    picker.addEventListener('cancel', function () {
      picker.remove();
      reply(0, 0);
    }, { once: true });
    picker.addEventListener('change', function () {
      var file = picker.files[0];
      picker.remove();
      if (!file) { reply(0, 0); return; }
      if (file.size === 0) { reply(0, -1); return; }
      if (file.size > maxBytes) { reply(0, -2); return; }

      file.arrayBuffer().then(function (buffer) {
        var pointer = _malloc(buffer.byteLength);
        if (!pointer) { reply(0, -1); return; }
        try {
          HEAPU8.set(new Uint8Array(buffer), pointer);
          reply(pointer, buffer.byteLength);
        } finally {
          _free(pointer);
        }
      }, function () { reply(0, -1); });
    }, { once: true });
    try {
      if (typeof picker.showPicker === 'function') picker.showPicker();
      else picker.click();
    } catch (error) {
      picker.remove();
      reply(0, -1);
    }
  },
  SyncDiceboundMapObjectCatalog__deps: ['$FS'],
  SyncDiceboundMapObjectCatalog: function () {
    FS.syncfs(false, function (error) {
      if (error) console.warn('[Dicebound] Could not store the map object catalog.', error);
    });
  }
});
