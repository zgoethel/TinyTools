// Drives the /converter pages: the two format dropdowns, the swap button,
// and the dropzone form. Data comes from the #converterData JSON block
// rendered by _ConverterControls.cshtml.
//
// Every /converter page behaves the same, whether it is the bare landing
// page or a routed pair: dropping a file detects the source format from its
// extension (data.exts, built from the registry), rebuilds the "to" dropdown
// from data.compat/data.names, and points the form at /converter/{from}/{to}
// — all without a page load, so the dropped file is never re-uploaded. A
// chosen "to" only survives a "from" change when it is still a valid target
// for the new source. Dropdown changes and the swap button are client-side
// too; the routed URL is the initial state only. The tag-helper-rendered
// form action seeds the initial submit URL and carries the antiforgery
// token; JS rewrites the action as formats change. The submit button ships
// server-side disabled, so conversion requires JS (unchanged from before).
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
    var inFlight = false; // a conversion fetch is running; keep the button pinned

    function targetsFor(fromId) {
        return data.compat[fromId] || [];
    }

    function swapPossible() {
        var from = fromSelect.value, to = toSelect.value;
        return !!from && !!to && targetsFor(to).indexOf(from) !== -1;
    }

    function updateSwapButton() {
        swapBtn.style.display = swapPossible() ? '' : 'none';
    }

    // Rebuild the "to" dropdown from the compat map, keeping `preferred`
    // selected when it is still a valid target for the current "from".
    // Options are ordered by display name to match the server-rendered list.
    function populateTargets(preferred) {
        toSelect.textContent = '';
        var placeholder = document.createElement('option');
        placeholder.value = '';
        placeholder.textContent = 'Select a target\u2026';
        toSelect.appendChild(placeholder);
        targetsFor(fromSelect.value).slice().sort(function (a, b) {
            var nameA = (data.names[a] || a).toLowerCase();
            var nameB = (data.names[b] || b).toLowerCase();
            return nameA < nameB ? -1 : nameA > nameB ? 1 : 0;
        }).forEach(function (id) {
            var option = document.createElement('option');
            option.value = id;
            option.textContent = data.names[id] || id;
            toSelect.appendChild(option);
        });
        if (preferred && targetsFor(fromSelect.value).indexOf(preferred) !== -1) {
            toSelect.value = preferred;
        }
    }

    // Point the form at /converter/{from}/{to} and gate the submit button on
    // a picked file plus both formats being chosen. The button label always
    // tracks the chosen target. While a conversion is in flight the action,
    // label, and disabled state are left alone so mid-flight dropdown tweaks
    // cannot re-enable the button or clobber "Converting…".
    function updateFormState() {
        var ready = !!(fromSelect.value && toSelect.value && fileInput.files.length);
        if (ready && !inFlight) {
            form.action = data.root + '/' + encodeURIComponent(fromSelect.value) +
                '/' + encodeURIComponent(toSelect.value);
        }
        if (!inFlight) {
            convertBtn.textContent = toSelect.value
                ? 'Convert to ' + (data.names[toSelect.value] || toSelect.value)
                : 'Convert';
        }
        convertBtn.disabled = inFlight || !ready;
    }

    function hideDetected() {
        if (detectedBox) {
            detectedBox.classList.add('d-none');
        }
    }

    if (fromSelect && toSelect && swapBtn) {
        fromSelect.addEventListener('change', function () {
            // A manual source change invalidates any earlier detection, and
            // "to" only survives if it is still valid for the new "from".
            hideDetected();
            populateTargets(toSelect.value);
            updateSwapButton();
            updateFormState();
        });

        toSelect.addEventListener('change', function () {
            updateSwapButton();
            updateFormState();
        });

        swapBtn.addEventListener('click', function () {
            if (!fromSelect.value || !toSelect.value) {
                return;
            }
            var previousFrom = fromSelect.value;
            fromSelect.value = toSelect.value;
            hideDetected();
            populateTargets(previousFrom); // the old "from" is now the target
            updateSwapButton();
            updateFormState();
        });
    }

    if (!dropzone || !fileInput || !form) {
        return;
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
            hideDetected();
            convertBtn.disabled = true;
            showError('"' + file.name + '" is ' + formatBytes(file.size) +
                ', over the limit of ' + formatBytes(data.maxBytes) + '.');
            return;
        }
        var detected = data.exts[fileExtension(file.name) || ''] || null;
        if (!detected) {
            // The extension belongs to no source format, so no manual "from"
            // choice could ever make this file convertible (the server
            // re-checks the extension) — treat it like the oversize path.
            fileInput.value = '';
            fileSummary.classList.add('d-none');
            hideDetected();
            convertBtn.disabled = true;
            showError('"' + file.name + '" is not a supported file type.');
            return;
        }
        fromSelect.value = detected;
        populateTargets(toSelect.value); // keep "to" only if still valid
        if (detectedBox) {
            detectedBox.textContent = 'Detected: ' + (data.names[detected] || detected) +
                (toSelect.value ? '' : ' \u2014 choose a target format above.');
            detectedBox.classList.remove('d-none');
        }
        fileSummary.textContent = 'Selected: ' + file.name + ' (' + formatBytes(file.size) + ')';
        fileSummary.classList.remove('d-none');
        updateFormState();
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
        // Defense in depth: the disabled button is the normal gate, but a
        // submit without both formats would post to a stale action.
        if (!fromSelect.value || !toSelect.value) {
            showError('Choose a source and target format first.');
            return;
        }

        inFlight = true;
        convertBtn.disabled = true;
        convertBtn.textContent = 'Converting\u2026';
        try {
            // The tag helper renders the routed pair as the initial action;
            // updateFormState() rewrites it whenever the formats change.
            var response = await fetch(form.action, {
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
            inFlight = false;
            // Re-gate the button and restore its label (the form is still
            // ready unless the file was cleared).
            updateFormState();
        }
    });
})();
