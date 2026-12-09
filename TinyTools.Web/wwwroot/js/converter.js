// Drives the /converter pages: the two format dropdowns, the swap button,
// and the dropzone form. Data comes from the #converterData JSON block
// rendered by _ConverterControls.cshtml.
//
// Two modes:
//  - routed (/converter/{from}[/{to}]): the server rendered the form for a
//    concrete pair; dropdown changes navigate.
//  - landing (/converter, no "from"): a universal dropzone. Dropping a file
//    detects the source format from its extension (data.exts, built from the
//    registry), fills the "to" dropdown from data.compat/data.names, and
//    points the form at /converter/{from}/{to} — all without a page load, so
//    the dropped file is never re-uploaded. "to" only survives a "from"
//    change when it is still a valid target for the new source.
(function () {
    'use strict';

    var dataEl = document.getElementById('converterData');
    if (!dataEl) {
        return;
    }
    var data = JSON.parse(dataEl.textContent);

    var fromSelect = document.getElementById('fromSelect');
    var toSelect = document.getElementById('toSelect');
    var swapBtn = document.getElementById('swapBtn');
    var dropzone = document.getElementById('dropzone');
    var fileInput = document.getElementById('fileInput');
    var fileSummary = document.getElementById('fileSummary');
    var form = document.getElementById('convertForm');
    var convertBtn = document.getElementById('convertBtn');
    var errorBox = document.getElementById('convertError');
    var successBox = document.getElementById('convertSuccess');
    var detectedBox = document.getElementById('detectedFormat');
    var landing = !data.from;

    function targetsFor(fromId) {
        return data.compat[fromId] || [];
    }

    function navigate(fromId, toId) {
        var url = data.root + '/' + encodeURIComponent(fromId);
        if (toId) {
            url += '/' + encodeURIComponent(toId);
        }
        window.location.assign(url);
    }

    function swapPossible() {
        var from = fromSelect.value, to = toSelect.value;
        return !!from && !!to && targetsFor(to).indexOf(from) !== -1;
    }

    function updateSwapButton() {
        swapBtn.style.display = swapPossible() ? '' : 'none';
    }

    // Landing mode: rebuild the "to" dropdown from the compat map, keeping
    // `preferred` selected when it is still a valid target for the new "from".
    function populateTargets(preferred) {
        toSelect.textContent = '';
        var placeholder = document.createElement('option');
        placeholder.value = '';
        placeholder.textContent = 'Select a target\u2026';
        toSelect.appendChild(placeholder);
        targetsFor(fromSelect.value).forEach(function (id) {
            var option = document.createElement('option');
            option.value = id;
            option.textContent = data.names[id] || id;
            toSelect.appendChild(option);
        });
        if (preferred && targetsFor(fromSelect.value).indexOf(preferred) !== -1) {
            toSelect.value = preferred;
        }
    }

    // Landing mode: aim the form at /converter/{from}/{to} and gate the submit
    // button on a picked file plus both formats being chosen.
    function updateFormState() {
        if (!landing) {
            return;
        }
        var ready = !!(fromSelect.value && toSelect.value && fileInput.files.length);
        if (ready) {
            form.action = data.root + '/' + encodeURIComponent(fromSelect.value) +
                '/' + encodeURIComponent(toSelect.value);
            convertBtn.textContent = 'Convert to ' + (data.names[toSelect.value] || toSelect.value);
        } else {
            convertBtn.textContent = convertLabel;
        }
        convertBtn.disabled = !ready;
    }

    if (fromSelect && toSelect && swapBtn) {
        fromSelect.addEventListener('change', function () {
            if (landing) {
                // A manual source change invalidates any earlier detection.
                if (detectedBox) {
                    detectedBox.classList.add('d-none');
                }
                // "to" only survives if it is still valid for the new "from".
                populateTargets(toSelect.value);
                updateSwapButton();
                updateFormState();
                return;
            }
            // Clear "to" when it no longer matches the new "from" (or equals it).
            if (!toSelect.value ||
                toSelect.value === fromSelect.value ||
                targetsFor(fromSelect.value).indexOf(toSelect.value) === -1) {
                toSelect.value = '';
            }
            updateSwapButton();
            navigate(fromSelect.value, toSelect.value);
        });

        toSelect.addEventListener('change', function () {
            updateSwapButton();
            if (landing) {
                updateFormState();
                return;
            }
            if (toSelect.value) {
                navigate(fromSelect.value, toSelect.value);
            }
        });

        swapBtn.addEventListener('click', function () {
            if (!fromSelect.value || !toSelect.value) {
                return;
            }
            if (landing) {
                var previousFrom = fromSelect.value;
                fromSelect.value = toSelect.value;
                if (detectedBox) {
                    detectedBox.classList.add('d-none');
                }
                populateTargets(previousFrom); // the old "from" is now the target
                updateSwapButton();
                updateFormState();
                return;
            }
            navigate(toSelect.value, fromSelect.value);
        });
    }

    if (!dropzone || !fileInput || !form) {
        return;
    }

    var convertLabel = convertBtn.textContent.replace(/\s+/g, ' ').trim();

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

    function formatBytes(bytes) {
        if (bytes >= 1024 * 1024 * 1024) {
            return (bytes / (1024 * 1024 * 1024)).toFixed(2) + ' GB';
        }
        return (bytes / (1024 * 1024)).toFixed(2) + ' MB';
    }

    // Extension of a file name (leading dot, lowercased), or null. dot >= 0
    // treats a bare ".png" as an extension, matching the server's EndsWith
    // check in ConversionFormat.MatchesFile.
    function fileExtension(fileName) {
        var dot = fileName.lastIndexOf('.');
        return dot >= 0 ? fileName.slice(dot).toLowerCase() : null;
    }

    function acceptFile(fileList) {
        errorBox.classList.add('d-none');
        successBox.classList.add('d-none');
        if (!fileList || fileList.length === 0) {
            return;
        }
        var file = fileList[0];
        if (data.maxBytes && file.size > data.maxBytes) {
            fileInput.value = '';
            fileSummary.classList.add('d-none');
            convertBtn.disabled = true;
            showError('"' + file.name + '" is ' + formatBytes(file.size) +
                ', over the limit of ' + formatBytes(data.maxBytes) + '.');
            return;
        }
        if (landing) {
            var detected = data.exts[fileExtension(file.name) || ''] || null;
            if (detected) {
                fromSelect.value = detected;
                populateTargets(toSelect.value); // keep "to" only if still valid
                if (detectedBox) {
                    detectedBox.textContent = 'Detected: ' + (data.names[detected] || detected) +
                        (toSelect.value ? '' : ' \u2014 choose a target format above.');
                    detectedBox.classList.remove('d-none');
                }
            } else {
                showError('Could not detect the format of "' + file.name +
                    '" \u2014 choose the source format above.');
            }
        }
        fileSummary.textContent = 'Selected: ' + file.name + ' (' + formatBytes(file.size) + ')';
        fileSummary.classList.remove('d-none');
        if (landing) {
            updateFormState();
        } else {
            convertBtn.disabled = false;
        }
    }

    dropzone.addEventListener('click', function (event) {
        // The hidden input lives inside the dropzone: a click that bubbles up
        // from the input itself must not re-trigger fileInput.click() (recursion).
        if (event.target !== fileInput) {
            fileInput.click();
        }
    });
    dropzone.addEventListener('keydown', function (event) {
        if (event.key === 'Enter' || event.key === ' ') {
            event.preventDefault();
            fileInput.click();
        }
    });
    ['dragenter', 'dragover'].forEach(function (name) {
        dropzone.addEventListener(name, function (event) {
            event.preventDefault();
            dropzone.classList.add('dropzone--hover');
        });
    });
    ['dragleave', 'drop'].forEach(function (name) {
        dropzone.addEventListener(name, function (event) {
            event.preventDefault();
            dropzone.classList.remove('dropzone--hover');
        });
    });
    dropzone.addEventListener('drop', function (event) {
        if (event.dataTransfer && event.dataTransfer.files.length) {
            fileInput.files = event.dataTransfer.files;
            acceptFile(fileInput.files);
        }
    });
    fileInput.addEventListener('change', function () {
        acceptFile(fileInput.files);
    });

    form.addEventListener('submit', async function (event) {
        event.preventDefault();
        if (!fileInput.files.length) {
            showError('Choose a file to convert first.');
            return;
        }
        // Routed pages render the pair into the form's action; the landing
        // page sets it in updateFormState() once both formats are chosen.
        var url = form.getAttribute('action') || window.location.href;

        convertBtn.disabled = true;
        convertBtn.textContent = 'Converting\u2026';
        try {
            var response = await fetch(url, {
                method: 'POST',
                body: new FormData(form),
            });

            if (response.ok) {
                var blob = await response.blob();
                var disposition = response.headers.get('Content-Disposition') || '';
                var match = /filename\*=(?:UTF-8'')?([^;]+)/i.exec(disposition);
                var downloadName = match
                    ? decodeURIComponent(match[1].replace(/"/g, ''))
                    : 'converted';
                var link = document.createElement('a');
                link.href = URL.createObjectURL(blob);
                link.download = downloadName;
                document.body.appendChild(link);
                link.click();
                link.remove();
                // Safari/Firefox may start the blob download asynchronously;
                // revoking immediately can abort it.
                setTimeout(function () { URL.revokeObjectURL(link.href); }, 10000);
                showSuccess('Done \u2014 "' + downloadName + '" should start downloading.');
            } else {
                var message = 'Conversion failed.';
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
            if (landing) {
                // Re-gate the button and restore its "Convert to X" label
                // (the form is still ready unless the file was cleared).
                updateFormState();
            } else {
                convertBtn.textContent = convertLabel;
                convertBtn.disabled = false;
            }
        }
    });
})();
