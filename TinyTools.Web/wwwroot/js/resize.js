// Drives /resize: mode panes, a client-side upload size pre-check, source
// image probing (dimension prefill, live aspect lock, percent previews,
// max-file-size fit hints), and the fetch-then-blob download flow. Data
// comes from the #resizeData JSON block.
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

    var widthInput = document.getElementById('widthInput');
    var heightInput = document.getElementById('heightInput');
    var lockAspect = document.getElementById('lockAspect');
    var percentInput = document.getElementById('percentInput');
    var targetSizeInput = document.getElementById('targetSizeInput');
    var targetUnit = document.getElementById('targetUnit');
    var formatSelect = document.getElementById('formatSelect');
    var sourceInfo = document.getElementById('sourceInfo');
    var percentPreview = document.getElementById('percentPreview');
    var fitHint = document.getElementById('fitHint');

    var source = null; // { width, height, bytes } once the upload is probed
    var lastEditedSide = 'width';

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
        loadSourceInfo(file);
    });

    // Read the chosen image's pixel dimensions client-side so the form can
    // prefill them, mirror the aspect lock live, and preview outputs.
    function loadSourceInfo(file) {
        source = null;
        sourceInfo.classList.add('d-none');
        if (!file) {
            updateDerived();
            return;
        }
        var url = URL.createObjectURL(file);
        var img = new Image();
        img.onload = function () {
            URL.revokeObjectURL(url);
            source = { width: img.naturalWidth, height: img.naturalHeight, bytes: file.size };
            sourceInfo.textContent = file.name + ' \u2014 ' + source.width + '\u00d7' +
                source.height + ' px, ' + formatBytes(file.size) +
                ' (aspect ' + ratio(source.width, source.height) + ')';
            sourceInfo.classList.remove('d-none');
            widthInput.value = source.width;
            heightInput.value = source.height;
            updateDerived();
        };
        img.onerror = function () {
            URL.revokeObjectURL(url);
            // Dimensions unknown to the browser (e.g. TIFF): size still works.
            source = { width: 0, height: 0, bytes: file.size };
            sourceInfo.textContent = file.name + ' \u2014 ' + formatBytes(file.size);
            sourceInfo.classList.remove('d-none');
            updateDerived();
        };
        img.src = url;
    }

    function ratio(width, height) {
        function gcd(a, b) {
            return b ? gcd(b, a % b) : a;
        }
        var d = gcd(width, height) || 1;
        return (width / d) + ':' + (height / d);
    }

    // Aspect lock feedback: editing one side rewrites the other immediately.
    function syncLockedSide(from) {
        if (!lockAspect.checked || !source || !source.width || !source.height) {
            return;
        }
        var value = parseInt(from.value, 10);
        if (isNaN(value) || value < 1) {
            return;
        }
        var other = from === widthInput ? heightInput : widthInput;
        var scale = from === widthInput
            ? source.height / source.width
            : source.width / source.height;
        other.value = Math.max(1, Math.round(value * scale));
    }

    widthInput.addEventListener('input', function () {
        lastEditedSide = 'width';
        syncLockedSide(this);
        updateDerived();
    });
    heightInput.addEventListener('input', function () {
        lastEditedSide = 'height';
        syncLockedSide(this);
        updateDerived();
    });
    lockAspect.addEventListener('change', function () {
        if (this.checked) {
            syncLockedSide(lastEditedSide === 'width' ? widthInput : heightInput);
        }
    });

    percentInput.addEventListener('input', updateDerived);
    targetSizeInput.addEventListener('input', updateDerived);
    targetUnit.addEventListener('change', updateDerived);
    formatSelect.addEventListener('change', updateDerived);

    function updateDerived() {
        updatePercentPreview();
        updateFitHint();
    }

    function updatePercentPreview() {
        if (!source || !source.width || !source.height) {
            percentPreview.classList.add('d-none');
            return;
        }
        var percent = parseFloat(percentInput.value);
        if (isNaN(percent) || percent <= 0) {
            percentPreview.classList.add('d-none');
            return;
        }
        // Matches the server's ceil rounding (ImageResizeService.Px).
        var outWidth = Math.max(1, Math.ceil(source.width * percent / 100));
        var outHeight = Math.max(1, Math.ceil(source.height * percent / 100));
        percentPreview.textContent = 'Resolution: ' + source.width + '\u00d7' + source.height +
            ' \u2192 ' + outWidth + '\u00d7' + outHeight;
        percentPreview.classList.remove('d-none');
    }

    function updateFitHint() {
        var size = parseFloat(targetSizeInput.value);
        var maxBytes = isNaN(size) || size <= 0
            ? null
            : Math.round(size * (targetUnit.value === 'mb' ? 1024 * 1024 : 1024));
        if (!source || !source.bytes || maxBytes === null) {
            fitHint.classList.add('d-none');
            return;
        }
        if (source.bytes > maxBytes) {
            fitHint.textContent = 'The upload (' + formatBytes(source.bytes) +
                ') exceeds this maximum; the output will be shrunk to fit.';
            fitHint.className = 'small mt-1 text-muted';
        } else if (!formatSelect.value) {
            fitHint.textContent = 'The upload (' + formatBytes(source.bytes) +
                ') is already under this maximum; it will be returned unchanged.';
            fitHint.className = 'small mt-1 text-success';
        } else {
            fitHint.textContent = 'The upload (' + formatBytes(source.bytes) +
                ') is already under this maximum; the size stays the same, ' +
                'only the format changes.';
            fitHint.className = 'small mt-1 text-success';
        }
    }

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
                var note = response.headers.get('X-Resize-Note');
                showSuccess('Done \u2014 "' + downloadName + '" (' + formatBytes(blob.size) +
                    ') should start downloading.' + (note ? ' ' + note : ''));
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
