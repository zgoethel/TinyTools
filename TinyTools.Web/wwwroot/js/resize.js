// Drives /resize: mode panes, a client-side upload size pre-check, and the
// fetch-then-blob download flow. Data comes from the #resizeData JSON block.
(function () {
    'use strict';

    var form = document.getElementById('resizeForm');
    if (!form) {
        return;
    }
    var data = JSON.parse(document.getElementById('resizeData').textContent);

    var fileInput = document.getElementById('fileInput');
    var resizeBtn = document.getElementById('resizeBtn');
    var errorBox = document.getElementById('resizeError');
    var successBox = document.getElementById('resizeSuccess');

    var panes = {
        dimensions: document.getElementById('pane-dimensions'),
        percent: document.getElementById('pane-percent'),
        filesize: document.getElementById('pane-filesize'),
    };

    function showMode(mode) {
        for (var key in panes) {
            if (panes.hasOwnProperty(key)) {
                panes[key].classList.toggle('d-none', key !== mode);
            }
        }
    }

    var modeInputs = form.querySelectorAll('input[name="mode"]');
    for (var i = 0; i < modeInputs.length; i++) {
        modeInputs[i].addEventListener('change', function () {
            showMode(this.value);
        });
    }
    if (modeInputs.length) {
        showMode(form.querySelector('input[name="mode"]:checked').value);
    }

    function formatBytes(bytes) {
        if (bytes >= 1024 * 1024) {
            return (bytes / (1024 * 1024)).toFixed(2) + ' MB';
        }
        return (bytes / 1024).toFixed(1) + ' KB';
    }

    function showError(message) {
        errorBox.textContent = message;
        errorBox.classList.remove('d-none');
        successBox.classList.add('d-none');
    }

    function showSuccess(message) {
        successBox.textContent = message;
        successBox.classList.remove('d-none');
        errorBox.classList.add('d-none');
    }

    fileInput.addEventListener('change', function () {
        var file = fileInput.files[0];
        if (file && data.maxBytes && file.size > data.maxBytes) {
            fileInput.value = '';
            showError('"' + file.name + '" is ' + formatBytes(file.size) +
                ', over the limit of ' + formatBytes(data.maxBytes) + '.');
            return;
        }
        errorBox.classList.add('d-none');
    });

    form.addEventListener('submit', async function (event) {
        event.preventDefault();
        if (!fileInput.files.length) {
            showError('Choose a file to resize first.');
            return;
        }

        resizeBtn.disabled = true;
        resizeBtn.textContent = 'Resizing\u2026';
        try {
            var response = await fetch(window.location.href, {
                method: 'POST',
                body: new FormData(form),
            });

            if (response.ok) {
                var blob = await response.blob();
                var disposition = response.headers.get('Content-Disposition') || '';
                var match = /filename\*=(?:UTF-8'')?([^;]+)/i.exec(disposition);
                var downloadName = match
                    ? decodeURIComponent(match[1].replace(/"/g, ''))
                    : 'resized-image';
                var link = document.createElement('a');
                link.href = URL.createObjectURL(blob);
                link.download = downloadName;
                document.body.appendChild(link);
                link.click();
                link.remove();
                // Safari/Firefox may start the blob download asynchronously;
                // revoking immediately can abort it.
                setTimeout(function () { URL.revokeObjectURL(link.href); }, 10000);
                showSuccess('Done \u2014 "' + downloadName + '" (' + formatBytes(blob.size) +
                    ') should start downloading.');
            } else {
                var message = 'Resize failed.';
                try {
                    var payload = await response.json();
                    if (payload && payload.error) {
                        message = payload.error;
                    }
                } catch (ignored) {
                    // non-JSON error response; keep the generic message
                }
                showError(message);
            }
        } catch (networkError) {
            showError('Network error: ' + networkError.message);
        } finally {
            resizeBtn.textContent = 'Resize';
            resizeBtn.disabled = false;
        }
    });
})();
