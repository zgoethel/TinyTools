// Drives the /converter pages: the dropzone form and the "Convert to"
// dropdown below it. Data comes from the #converterData JSON block rendered
// by _ConverterLayout.cshtml.
//
// The source format has no dropdown: it is memory-only (fromFormat), seeded
// from the routed URL pre-fill (data.from) and then replaced whenever a
// dropped file's extension is detected (data.exts, built from the registry).
// Every /converter page behaves the same, whether it is the bare landing
// page or a routed pair: dropping a file rebuilds the "to" dropdown from
// data.compat/data.names and points the form at /converter/{from}/{to}
// — all without a page load, so the dropped file is never re-uploaded. A
// chosen "to" only survives a new detection when it is still a valid target
// for the new source. The address bar mirrors the on-screen pair
// (history.replaceState — format ids, no history entries) and the heading
// plus tab title follow the detected source's family label (the server
// renders the initial values). The tag-helper-rendered form action seeds
// the initial submit URL and carries the antiforgery token; JS rewrites the
// action as formats change. The submit button ships server-side disabled,
// so conversion requires JS (unchanged from before).
(function () {
    'use strict';

    var dataEl = document.getElementById('converterData');
    if (!dataEl) {
        return;
    }
    var data = JSON.parse(dataEl.textContent);

    var toSelect = document.getElementById('toSelect');
    var dropzone = document.getElementById('dropzone');
    var fileInput = document.getElementById('fileInput');
    var fileSummary = document.getElementById('fileSummary');
    var form = document.getElementById('convertForm');
    var convertBtn = document.getElementById('convertBtn');
    var errorBox = document.getElementById('convertError');
    var successBox = document.getElementById('convertSuccess');
    var detectedBox = document.getElementById('detectedFormat');
    var pageTitle = document.getElementById('pageTitle');
    var inFlight = false; // a conversion fetch is running; keep the button pinned

    // The in-memory source format: the routed URL pre-fill until a dropped
    // file's detection replaces it. Never rendered; it only feeds the form
    // action and the target lookup.
    var fromFormat = data.from || null;

    function targetsFor(fromId) {
        return data.compat[fromId] || [];
    }

    // Rebuild the "to" dropdown from the compat map, keeping `preferred`
    // selected when it is still a valid target for the current source.
    // Options are ordered by display name to match the server-rendered list.
    function populateTargets(preferred) {
        toSelect.textContent = '';
        var placeholder = document.createElement('option');
        placeholder.value = '';
        placeholder.textContent = 'Select a target\u2026';
        toSelect.appendChild(placeholder);
        targetsFor(fromFormat).slice().sort(function (a, b) {
            var nameA = (data.names[a] || a).toLowerCase();
            var nameB = (data.names[b] || b).toLowerCase();
            return nameA < nameB ? -1 : nameA > nameB ? 1 : 0;
        }).forEach(function (id) {
            var option = document.createElement('option');
            option.value = id;
            option.textContent = data.names[id] || id;
            toSelect.appendChild(option);
        });
        if (preferred && targetsFor(fromFormat).indexOf(preferred) !== -1) {
            toSelect.value = preferred;
        }
    }

    // Reflect the current SOURCE in the heading and the tab title, using
    // the family label (falling back to the format's own display name for
    // standalone formats — the same rule as the server-rendered
    // SourceLabel). Target picks deliberately do NOT affect these. The
    // title suffix matches what _Layout.cshtml appends.
    function updateHeadings() {
        var label = fromFormat
            ? (data.families[fromFormat] || data.names[fromFormat] || fromFormat)
            : 'a file';
        if (pageTitle) {
            pageTitle.textContent = 'Convert ' + label;
        }
        document.title = (fromFormat ? 'Convert ' + label : 'File converter') + ' - TinyTools';
    }

    // Keep the address bar in sync with the on-screen pair, using format
    // ids (the same values the form action and the server routes use).
    // replaceState (not pushState): selection changes must not spam the
    // back button; the routed URL stays a single entry that deep links open.
    function syncAddressBar() {
        var url = data.root;
        if (fromFormat) {
            url += '/' + encodeURIComponent(fromFormat);
            if (toSelect.value) {
                url += '/' + encodeURIComponent(toSelect.value);
            }
        }
        url += window.location.hash; // keep any deep-link fragment intact
        var current = window.location.pathname + window.location.search + window.location.hash;
        if (current !== url) {
            history.replaceState(null, '', url);
        }
    }

    // Point the form at /converter/{from}/{to} and gate the submit button on
    // a picked file plus both formats being known. The button label always
    // tracks the chosen target. While a conversion is in flight the action,
    // label, and disabled state are left alone so mid-flight dropdown tweaks
    // cannot re-enable the button or clobber "Converting…".
    function updateFormState() {
        var ready = !!(fromFormat && toSelect.value && fileInput.files.length);
        if (ready && !inFlight) {
            form.action = data.root + '/' + encodeURIComponent(fromFormat) +
                '/' + encodeURIComponent(toSelect.value);
        }
        if (!inFlight) {
            convertBtn.textContent = toSelect.value
                ? 'Convert to ' + (data.names[toSelect.value] || toSelect.value)
                : 'Convert';
            syncAddressBar();
        }
        convertBtn.disabled = inFlight || !ready;
    }

    function hideDetected() {
        if (detectedBox) {
            detectedBox.classList.add('d-none');
        }
    }

    // toSelect is always in the markup (the universal form renders it);
    // the optional guards elsewhere are for the message boxes only.
    toSelect.addEventListener('change', updateFormState);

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
        if (inFlight) {
            // A conversion fetch is running: accepting a new file here
            // would swap the source format, dropdown and summary
            // mid-request, leaving the completion message talking about
            // the old conversion. Refuse the pick and keep the in-flight
            // state untouched (the FormData was already captured at
            // submit time, so clearing the input is safe).
            fileInput.value = '';
            showError('Please wait — a conversion is already running.');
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
            // The extension belongs to no source format, so this file can
            // never be converted (the server re-checks the extension) —
            // treat it like the oversize path.
            fileInput.value = '';
            fileSummary.classList.add('d-none');
            hideDetected();
            convertBtn.disabled = true;
            showError('"' + file.name + '" is not a supported file type.');
            return;
        }
        fromFormat = detected;
        updateHeadings(); // heading/tab title follow the detected source
        populateTargets(toSelect.value); // keep "to" only if still valid
        if (detectedBox) {
            detectedBox.textContent = 'Detected: ' + (data.names[detected] || detected) +
                (toSelect.value ? '' : ' \u2014 choose a target format below.');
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
        if (!fromFormat) {
            showError('Drop a supported file first.');
            return;
        }
        if (!toSelect.value) {
            showError('Choose a target format first.');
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
