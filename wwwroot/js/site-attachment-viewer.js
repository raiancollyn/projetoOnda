(function () {
    "use strict";

    const Onda = window.OndaModules = window.OndaModules || {};

    const IMAGE_TYPES = new Set([
        "image/png", "image/jpeg", "image/gif", "image/webp", "image/avif", "image/bmp"
    ]);
    const AUDIO_TYPES = new Set([
        "audio/mpeg", "audio/mp4", "audio/aac", "audio/ogg",
        "audio/wav", "audio/webm", "audio/flac", "audio/opus"
    ]);
    const VIDEO_TYPES = new Set([
        "video/mp4", "video/webm", "video/ogg", "video/quicktime"
    ]);
    const TEXT_TYPES = new Set([
        "text/plain", "text/csv", "text/markdown", "text/xml", "application/json"
    ]);
    const DOCX_TYPES = new Set([
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
    ]);
    const SPREADSHEET_TYPES = new Set([
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/vnd.ms-excel",
        "application/vnd.oasis.opendocument.spreadsheet"
    ]);

    const MAX_TEXT_PREVIEW_BYTES = 512 * 1024;
    const MIN_SCALE = 1;
    const MAX_SCALE = 8;
    const ZOOM_STEP = 1.25;

    const KIND_LABELS = {
        image: "Imagem",
        audio: "Áudio",
        video: "Vídeo",
        pdf: "PDF",
        text: "Texto",
        docx: "Documento Word",
        spreadsheet: "Planilha",
        other: "Arquivo"
    };

    const MAX_SHEET_ROWS = 200;
    const MAX_SHEET_COLUMNS = 50;
    const vendorScripts = new Map();

    const ICONS = {
        close: '<svg class="attachment-viewer-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M6 6l12 12M18 6 6 18"/></svg>',
        download: '<svg class="attachment-viewer-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 3v12"/><path d="m7 10 5 5 5-5"/><path d="M5 21h14"/></svg>',
        plus: '<svg class="attachment-viewer-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M12 5v14M5 12h14"/></svg>',
        minus: '<svg class="attachment-viewer-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M5 12h14"/></svg>',
        file: '<svg class="attachment-viewer-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M14 2.5H6.5A2.5 2.5 0 0 0 4 5v14a2.5 2.5 0 0 0 2.5 2.5h11A2.5 2.5 0 0 0 20 19V8.5Z"/><path d="M14 2.5V8.5H20"/></svg>',
        audio: '<svg class="attachment-viewer-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M11 4.8 6.5 8.4H3.5v7.2h3l4.5 3.6Z"/><path d="M15.2 8.8a4.5 4.5 0 0 1 0 6.4"/><path d="M18.2 5.8a8.7 8.7 0 0 1 0 12.4"/></svg>',
        video: '<svg class="attachment-viewer-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="2.5" y="5" width="13" height="14" rx="2.4"/><path d="m15.5 10 6-3v10l-6-3"/></svg>'
    };

    let activeViewer = null;

    function normalizeMime(value) {
        return String(value || "").split(";")[0].trim().toLowerCase();
    }

    function extensionOf(name) {
        const match = /\.([a-z0-9]+)$/i.exec(String(name || ""));
        return match ? match[1].toLowerCase() : "";
    }

    function kindFor(name, mime) {
        const extension = extensionOf(name);
        if (extension === "docx" || DOCX_TYPES.has(mime)) return "docx";
        if (["xlsx", "xls", "ods"].includes(extension) || SPREADSHEET_TYPES.has(mime)) {
            return "spreadsheet";
        }
        if (IMAGE_TYPES.has(mime)) return "image";
        if (AUDIO_TYPES.has(mime)) return "audio";
        if (VIDEO_TYPES.has(mime)) return "video";
        if (mime === "application/pdf") return "pdf";
        if (TEXT_TYPES.has(mime)) return "text";
        return "other";
    }

    function inlineUrl(url) {
        return url + (url.includes("?") ? "&" : "?") + "inline=1";
    }

    function loadVendorScript(src, isReady) {
        if (isReady()) {
            return Promise.resolve();
        }
        if (vendorScripts.has(src)) {
            return vendorScripts.get(src);
        }

        const promise = new Promise((resolve, reject) => {
            const script = document.createElement("script");
            script.src = src;
            script.async = true;
            script.onload = () => {
                if (isReady()) {
                    resolve();
                } else {
                    vendorScripts.delete(src);
                    reject(new Error("vendor_unavailable"));
                }
            };
            script.onerror = () => {
                vendorScripts.delete(src);
                reject(new Error("vendor_load_failed"));
            };
            document.head.appendChild(script);
        });

        vendorScripts.set(src, promise);
        return promise;
    }

    function makeButton(className, action, iconName, label) {
        const button = document.createElement("button");
        button.type = "button";
        button.className = className;
        button.dataset.viewerAction = action;
        if (iconName) {
            button.innerHTML = ICONS[iconName];
        }
        if (label) {
            button.setAttribute("aria-label", label);
            button.title = label;
        }
        return button;
    }

    function makeDownloadLink(url, name, className, text) {
        const link = document.createElement("a");
        link.className = className;
        link.href = url;
        link.download = name;
        link.dataset.viewerAction = "download";
        link.title = `Baixar ${name}`;
        link.innerHTML = ICONS.download;
        if (text) {
            const span = document.createElement("span");
            span.textContent = text;
            link.appendChild(span);
        }
        return link;
    }

    function buildFallback(stage, name, downloadUrl, message) {
        const card = document.createElement("div");
        card.className = "attachment-viewer-fallback";
        const icon = document.createElement("span");
        icon.className = "attachment-viewer-fallback-icon";
        icon.innerHTML = ICONS.file;
        const title = document.createElement("strong");
        title.textContent = message || "Prévia não disponível para este tipo de arquivo.";
        const copy = document.createElement("p");
        copy.textContent = "Baixe o arquivo para abrir no aplicativo adequado.";
        const download = makeDownloadLink(
            downloadUrl,
            name,
            "attachment-viewer-download",
            "Baixar arquivo");
        card.append(icon, title, copy, download);
        stage.replaceChildren(card);
    }

    function buildError(stage, name, downloadUrl) {
        buildFallback(stage, name, downloadUrl, "Não foi possível carregar a prévia.");
    }

    function createImageViewer(stage, name, previewUrl, downloadUrl) {
        const canvas = document.createElement("div");
        canvas.className = "attachment-viewer-canvas";
        const image = document.createElement("img");
        image.className = "attachment-viewer-image";
        image.draggable = false;
        image.alt = name;
        image.decoding = "async";

        const error = document.createElement("p");
        error.className = "attachment-viewer-load-error";
        error.hidden = true;
        error.textContent = "Não foi possível carregar a imagem.";

        canvas.append(image, error);
        stage.replaceChildren(canvas);

        const state = { scale: 1, tx: 0, ty: 0 };
        const pointers = new Map();
        let dragStart = null;
        let pinchStart = null;

        const clamp = (value, min, max) => Math.min(max, Math.max(min, value));

        const clampTranslation = () => {
            const stageRect = canvas.getBoundingClientRect();
            const scaledWidth = image.clientWidth * state.scale;
            const scaledHeight = image.clientHeight * state.scale;
            const maxX = Math.max(0, (scaledWidth - stageRect.width) / 2);
            const maxY = Math.max(0, (scaledHeight - stageRect.height) / 2);
            state.tx = clamp(state.tx, -maxX, maxX);
            state.ty = clamp(state.ty, -maxY, maxY);
        };

        const applyTransform = () => {
            clampTranslation();
            image.style.transform =
                `translate3d(${state.tx.toFixed(2)}px, ${state.ty.toFixed(2)}px, 0) scale(${state.scale.toFixed(4)})`;
            canvas.classList.toggle("is-zoomed", state.scale > 1.001);
            if (activeViewer?.image) {
                activeViewer.image.scaleButton.textContent =
                    `${Math.round(state.scale * 100)}%`;
                activeViewer.image.zoomOut.disabled = state.scale <= 1.001;
                activeViewer.image.zoomIn.disabled = state.scale >= MAX_SCALE - 0.001;
            }
        };

        const zoomAt = (nextScale, clientX, clientY) => {
            const target = clamp(nextScale, MIN_SCALE, MAX_SCALE);
            if (Math.abs(target - state.scale) < 0.001) {
                return;
            }

            const rect = canvas.getBoundingClientRect();
            const centerX = rect.left + rect.width / 2;
            const centerY = rect.top + rect.height / 2;
            const px = (Number.isFinite(clientX) ? clientX : centerX) - centerX;
            const py = (Number.isFinite(clientY) ? clientY : centerY) - centerY;
            const ratio = target / state.scale;
            state.tx = px - (px - state.tx) * ratio;
            state.ty = py - (py - state.ty) * ratio;
            state.scale = target;
            if (target <= 1.001) {
                state.tx = 0;
                state.ty = 0;
            }
            applyTransform();
        };

        const reset = () => {
            state.scale = 1;
            state.tx = 0;
            state.ty = 0;
            applyTransform();
        };

        const zoomStep = (direction) => {
            const rect = canvas.getBoundingClientRect();
            zoomAt(
                state.scale * (direction > 0 ? ZOOM_STEP : 1 / ZOOM_STEP),
                rect.left + rect.width / 2,
                rect.top + rect.height / 2);
        };

        canvas.addEventListener("wheel", (event) => {
            event.preventDefault();
            const factor = event.deltaY < 0 ? 1.15 : 1 / 1.15;
            zoomAt(state.scale * factor, event.clientX, event.clientY);
        }, { passive: false });

        canvas.addEventListener("dblclick", (event) => {
            event.preventDefault();
            if (state.scale > 1.05) {
                reset();
            } else {
                zoomAt(2.5, event.clientX, event.clientY);
            }
        });

        const distance = (a, b) => Math.hypot(a.x - b.x, a.y - b.y);

        canvas.addEventListener("pointerdown", (event) => {
            if (event.pointerType === "mouse" && event.button !== 0) {
                return;
            }
            event.preventDefault();
            canvas.setPointerCapture?.(event.pointerId);
            pointers.set(event.pointerId, { x: event.clientX, y: event.clientY });

            if (pointers.size === 1) {
                dragStart = {
                    x: event.clientX,
                    y: event.clientY,
                    tx: state.tx,
                    ty: state.ty
                };
                pinchStart = null;
                canvas.classList.add("is-dragging");
            } else if (pointers.size === 2) {
                const [a, b] = Array.from(pointers.values());
                pinchStart = {
                    dist: distance(a, b),
                    scale: state.scale,
                    tx: state.tx,
                    ty: state.ty,
                    mx: (a.x + b.x) / 2,
                    my: (a.y + b.y) / 2
                };
                dragStart = null;
            }
        });

        const handleMove = (event) => {
            if (!pointers.has(event.pointerId)) {
                return;
            }
            pointers.set(event.pointerId, { x: event.clientX, y: event.clientY });

            if (pointers.size === 2 && pinchStart) {
                const [a, b] = Array.from(pointers.values());
                const dist = distance(a, b);
                const midX = (a.x + b.x) / 2;
                const midY = (a.y + b.y) / 2;
                const ratio = pinchStart.dist > 0 ? dist / pinchStart.dist : 1;
                const nextScale = clamp(pinchStart.scale * ratio, MIN_SCALE, MAX_SCALE);
                const rect = canvas.getBoundingClientRect();
                const centerX = rect.left + rect.width / 2;
                const centerY = rect.top + rect.height / 2;
                const relX = pinchStart.mx - centerX;
                const relY = pinchStart.my - centerY;
                const scaleRatio = nextScale / pinchStart.scale;

                state.scale = nextScale;
                state.tx = pinchStart.tx + (relX - pinchStart.tx) * (1 - scaleRatio) + (midX - pinchStart.mx);
                state.ty = pinchStart.ty + (relY - pinchStart.ty) * (1 - scaleRatio) + (midY - pinchStart.my);
                if (nextScale <= 1.001) {
                    state.tx = 0;
                    state.ty = 0;
                }
                applyTransform();
            } else if (pointers.size === 1 && dragStart) {
                state.tx = dragStart.tx + (event.clientX - dragStart.x);
                state.ty = dragStart.ty + (event.clientY - dragStart.y);
                applyTransform();
            }
        };

        const endPointer = (event) => {
            if (!pointers.has(event.pointerId)) {
                return;
            }
            pointers.delete(event.pointerId);

            if (pointers.size === 1) {
                const remaining = Array.from(pointers.values())[0];
                dragStart = {
                    x: remaining.x,
                    y: remaining.y,
                    tx: state.tx,
                    ty: state.ty
                };
                pinchStart = null;
            } else if (pointers.size === 0) {
                dragStart = null;
                pinchStart = null;
                canvas.classList.remove("is-dragging");
            }
        };

        canvas.addEventListener("pointermove", handleMove);
        canvas.addEventListener("pointerup", endPointer);
        canvas.addEventListener("pointercancel", endPointer);

        image.addEventListener("load", () => {
            error.hidden = true;
            applyTransform();
        });
        image.addEventListener("error", () => {
            error.hidden = false;
            image.hidden = true;
        });
        image.src = previewUrl;

        return {
            zoomIn: () => zoomStep(1),
            zoomOut: () => zoomStep(-1),
            reset,
            destroy: () => {
                pointers.clear();
                image.removeAttribute("src");
            }
        };
    }

    function createAudioViewer(stage, name, previewUrl, downloadUrl) {
        const wrap = document.createElement("div");
        wrap.className = "attachment-viewer-audio";
        const icon = document.createElement("span");
        icon.className = "attachment-viewer-audio-icon";
        icon.innerHTML = ICONS.audio;
        const title = document.createElement("strong");
        title.textContent = name;
        const audio = document.createElement("audio");
        audio.controls = true;
        audio.preload = "metadata";
        audio.src = previewUrl;
        audio.setAttribute("aria-label", `Áudio ${name}`);
        audio.addEventListener("error", () => {
            buildError(stage, name, downloadUrl);
        }, { once: true });
        wrap.append(icon, title, audio);
        stage.replaceChildren(wrap);

        return {
            destroy: () => {
                audio.pause();
                audio.removeAttribute("src");
                audio.load();
            }
        };
    }

    function createVideoViewer(stage, name, previewUrl, downloadUrl) {
        const video = document.createElement("video");
        video.className = "attachment-viewer-video";
        video.controls = true;
        video.playsInline = true;
        video.setAttribute("playsinline", "");
        video.preload = "metadata";
        video.src = previewUrl;
        video.setAttribute("aria-label", `Vídeo ${name}`);
        video.addEventListener("error", () => {
            buildError(stage, name, downloadUrl);
        }, { once: true });
        stage.replaceChildren(video);

        return {
            destroy: () => {
                video.pause();
                video.removeAttribute("src");
                video.load();
            }
        };
    }

    function createPdfViewer(stage, name, previewUrl) {
        const frame = document.createElement("iframe");
        frame.className = "attachment-viewer-frame";
        frame.src = previewUrl;
        frame.title = `PDF ${name}`;
        stage.replaceChildren(frame);
        return {
            destroy: () => {
                frame.removeAttribute("src");
            }
        };
    }

    function createTextViewer(stage, name, previewUrl, downloadUrl, sizeBytes) {
        if (Number.isFinite(sizeBytes) && sizeBytes > MAX_TEXT_PREVIEW_BYTES) {
            buildFallback(
                stage,
                name,
                downloadUrl,
                "Arquivo de texto grande demais para prévia (limite de 512 KB).");
            return {};
        }

        const loading = document.createElement("p");
        loading.className = "attachment-viewer-loading";
        loading.textContent = "Carregando prévia...";
        stage.replaceChildren(loading);

        let closed = false;
        const controller = new AbortController();

        fetch(previewUrl, { credentials: "same-origin", signal: controller.signal })
            .then((response) => {
                if (!response.ok) {
                    throw new Error("preview_failed");
                }
                return response.text();
            })
            .then((text) => {
                if (closed) {
                    return;
                }
                const pre = document.createElement("pre");
                pre.className = "attachment-viewer-text";
                pre.tabIndex = 0;
                pre.textContent = text;
                stage.replaceChildren(pre);
            })
            .catch(() => {
                if (closed) {
                    return;
                }
                buildError(stage, name, downloadUrl);
            });

        return {
            destroy: () => {
                closed = true;
                controller.abort();
            }
        };
    }

    function createDocxViewer(stage, name, previewUrl, downloadUrl) {
        const wrap = document.createElement("div");
        wrap.className = "attachment-viewer-document attachment-viewer-docx";
        const loading = document.createElement("p");
        loading.className = "attachment-viewer-loading";
        loading.textContent = "Carregando documento...";
        wrap.appendChild(loading);
        stage.replaceChildren(wrap);

        const controller = new AbortController();
        let closed = false;

        (async () => {
            try {
                const response = await fetch(previewUrl, {
                    credentials: "same-origin",
                    signal: controller.signal
                });
                if (!response.ok) {
                    throw new Error("docx_fetch_failed");
                }
                const blob = await response.blob();
                await loadVendorScript(
                    "/js/vendor/jszip.min.js",
                    () => typeof window.JSZip === "function");
                await loadVendorScript(
                    "/js/vendor/docx-preview.min.js",
                    () => Boolean(window.docx && typeof window.docx.renderAsync === "function"));
                if (closed) {
                    return;
                }

                await window.docx.renderAsync(blob, wrap, wrap, {
                    className: "docx",
                    inWrapper: true,
                    ignoreWidth: false,
                    ignoreHeight: false,
                    ignoreFonts: false,
                    breakPages: true,
                    renderHeaders: true,
                    renderFooters: true,
                    renderFootnotes: true,
                    renderEndnotes: true,
                    useBase64URL: true
                });
            } catch {
                if (!closed) {
                    buildError(stage, name, downloadUrl);
                }
            }
        })();

        return {
            destroy: () => {
                closed = true;
                controller.abort();
                wrap.replaceChildren();
            }
        };
    }

    function createSpreadsheetViewer(stage, name, previewUrl, downloadUrl) {
        const wrap = document.createElement("div");
        wrap.className = "attachment-viewer-document attachment-viewer-spreadsheet";
        const loading = document.createElement("p");
        loading.className = "attachment-viewer-loading";
        loading.textContent = "Carregando planilha...";
        wrap.appendChild(loading);
        stage.replaceChildren(wrap);

        const controller = new AbortController();
        let closed = false;

        const cellText = (cell) => {
            if (!cell) {
                return "";
            }
            if (cell.w !== undefined && cell.w !== null) {
                return String(cell.w);
            }
            if (cell.v !== undefined && cell.v !== null) {
                return String(cell.v);
            }
            return "";
        };

        (async () => {
            try {
                const response = await fetch(previewUrl, {
                    credentials: "same-origin",
                    signal: controller.signal
                });
                if (!response.ok) {
                    throw new Error("spreadsheet_fetch_failed");
                }
                const buffer = await response.arrayBuffer();
                await loadVendorScript(
                    "/js/vendor/xlsx.full.min.js",
                    () => Boolean(window.XLSX && typeof window.XLSX.read === "function"));
                if (closed) {
                    return;
                }

                const XLSX = window.XLSX;
                const workbook = XLSX.read(new Uint8Array(buffer), { type: "array" });
                const sheetNames = Array.isArray(workbook.SheetNames) ? workbook.SheetNames : [];
                if (sheetNames.length === 0) {
                    buildError(stage, name, downloadUrl);
                    return;
                }

                const tabs = document.createElement("div");
                tabs.className = "attachment-viewer-sheet-tabs";
                tabs.setAttribute("role", "tablist");
                tabs.setAttribute("aria-label", "Planilhas do arquivo");

                const host = document.createElement("div");
                host.className = "attachment-viewer-sheet-host";

                const note = document.createElement("p");
                note.className = "attachment-viewer-document-note";

                const renderSheet = (sheetName) => {
                    const sheet = workbook.Sheets[sheetName];
                    host.replaceChildren();
                    note.textContent = "";

                    if (tabs.hidden === false) {
                        for (const tab of tabs.querySelectorAll("button")) {
                            const active = tab.dataset.sheetName === sheetName;
                            tab.classList.toggle("is-selected", active);
                            tab.setAttribute("aria-pressed", active ? "true" : "false");
                        }
                    }

                    if (!sheet || !sheet["!ref"]) {
                        const empty = document.createElement("p");
                        empty.className = "attachment-viewer-loading";
                        empty.textContent = "Esta planilha está vazia.";
                        host.appendChild(empty);
                        return;
                    }

                    const range = XLSX.utils.decode_range(sheet["!ref"]);
                    const totalRows = range.e.r - range.s.r + 1;
                    const totalCols = range.e.c - range.s.c + 1;
                    const rows = Math.min(totalRows, MAX_SHEET_ROWS);
                    const columns = Math.min(totalCols, MAX_SHEET_COLUMNS);

                    const table = document.createElement("table");
                    table.className = "attachment-viewer-sheet";

                    const head = document.createElement("thead");
                    const headRow = document.createElement("tr");
                    const corner = document.createElement("th");
                    corner.className = "attachment-viewer-sheet-corner";
                    corner.scope = "col";
                    headRow.appendChild(corner);
                    for (let column = 0; column < columns; column += 1) {
                        const th = document.createElement("th");
                        th.scope = "col";
                        th.textContent = XLSX.utils.encode_col(range.s.c + column);
                        headRow.appendChild(th);
                    }
                    head.appendChild(headRow);
                    table.appendChild(head);

                    const body = document.createElement("tbody");
                    for (let row = 0; row < rows; row += 1) {
                        const tr = document.createElement("tr");
                        const rowHeader = document.createElement("th");
                        rowHeader.scope = "row";
                        rowHeader.className = "attachment-viewer-sheet-row";
                        rowHeader.textContent = String(range.s.r + row + 1);
                        tr.appendChild(rowHeader);

                        for (let column = 0; column < columns; column += 1) {
                            const td = document.createElement("td");
                            const address = XLSX.utils.encode_cell({
                                r: range.s.r + row,
                                c: range.s.c + column
                            });
                            const fullText = cellText(sheet[address]);
                            const text = fullText.length > 1000
                                ? `${fullText.slice(0, 1000)}…`
                                : fullText;
                            td.textContent = text;
                            if (text) {
                                td.title = fullText.length > 1000
                                    ? `${fullText.slice(0, 2000)}…`
                                    : fullText;
                            }
                            tr.appendChild(td);
                        }
                        body.appendChild(tr);
                    }
                    table.appendChild(body);
                    host.appendChild(table);

                    if (totalRows > rows || totalCols > columns) {
                        note.textContent =
                            `Prévia limitada a ${MAX_SHEET_ROWS} linhas e ${MAX_SHEET_COLUMNS} colunas. ` +
                            "Baixe o arquivo para ver a planilha completa.";
                    }
                };

                const nodes = [];
                if (sheetNames.length > 1) {
                    for (const sheetName of sheetNames) {
                        const tab = document.createElement("button");
                        tab.type = "button";
                        tab.className = "attachment-viewer-sheet-tab";
                        tab.dataset.sheetName = sheetName;
                        tab.setAttribute("aria-pressed", "false");
                        tab.textContent = sheetName;
                        tab.addEventListener("click", () => renderSheet(sheetName));
                        tabs.appendChild(tab);
                    }
                    nodes.push(tabs);
                } else {
                    tabs.hidden = true;
                }
                nodes.push(host, note);
                wrap.replaceChildren(...nodes);
                renderSheet(sheetNames[0]);
            } catch {
                if (!closed) {
                    buildError(stage, name, downloadUrl);
                }
            }
        })();

        return {
            destroy: () => {
                closed = true;
                controller.abort();
                wrap.replaceChildren();
            }
        };
    }

    function closeViewer() {
        const viewer = activeViewer;
        if (!viewer) {
            return;
        }
        activeViewer = null;

        document.removeEventListener("keydown", viewer.onKeyDown, true);
        document.documentElement.classList.remove("attachment-viewer-open");
        try {
            viewer.content?.destroy?.();
        } catch {
            // Ignore cleanup errors.
        }
        viewer.root.remove();

        if (typeof Onda.releaseFocus === "function") {
            try {
                Onda.releaseFocus();
            } catch {
                // Ignore.
            }
        } else if (viewer.previousFocus && typeof viewer.previousFocus.focus === "function") {
            viewer.previousFocus.focus({ preventScroll: true });
        }
    }

    function openViewerFromLink(link) {
        const url = link.dataset.attachmentUrl;
        if (!url) {
            return;
        }

        const name = link.dataset.attachmentName || "arquivo";
        const mime = normalizeMime(link.dataset.attachmentMime);
        const size = link.dataset.attachmentSize || "";
        const sizeBytes = Number(link.dataset.attachmentBytes);
        const kind = kindFor(name, mime);
        const previewUrl = inlineUrl(url);

        closeViewer();

        const previousFocus = document.activeElement;
        const root = document.createElement("div");
        root.className = "attachment-viewer-backdrop";
        root.dataset.attachmentViewerRoot = "";

        const dialog = document.createElement("section");
        dialog.className = "attachment-viewer";
        dialog.setAttribute("role", "dialog");
        dialog.setAttribute("aria-modal", "true");
        dialog.setAttribute("aria-labelledby", "attachment-viewer-title");
        dialog.tabIndex = -1;

        const bar = document.createElement("header");
        bar.className = "attachment-viewer-bar";

        const heading = document.createElement("div");
        heading.className = "attachment-viewer-heading";
        const title = document.createElement("strong");
        title.className = "attachment-viewer-title";
        title.id = "attachment-viewer-title";
        title.textContent = name;
        const subtitle = document.createElement("small");
        subtitle.className = "attachment-viewer-subtitle";
        subtitle.textContent = size
            ? `${size} · ${KIND_LABELS[kind]}`
            : KIND_LABELS[kind];
        heading.append(title, subtitle);

        const tools = document.createElement("div");
        tools.className = "attachment-viewer-tools";

        const zoomGroup = document.createElement("div");
        zoomGroup.className = "attachment-viewer-zoom";
        zoomGroup.hidden = kind !== "image";
        const zoomOut = makeButton("attachment-viewer-icon-button", "zoom-out", "minus", "Diminuir zoom");
        const scaleButton = document.createElement("button");
        scaleButton.type = "button";
        scaleButton.className = "attachment-viewer-scale";
        scaleButton.dataset.viewerAction = "zoom-reset";
        scaleButton.textContent = "100%";
        scaleButton.title = "Ajustar à tela";
        const zoomIn = makeButton("attachment-viewer-icon-button", "zoom-in", "plus", "Aumentar zoom");
        zoomGroup.append(zoomOut, scaleButton, zoomIn);

        const download = makeDownloadLink(url, name, "attachment-viewer-download", "Baixar");
        const closeButton = makeButton(
            "attachment-viewer-icon-button attachment-viewer-close",
            "close",
            "close",
            "Fechar visualizador");
        tools.append(zoomGroup, download, closeButton);
        bar.append(heading, tools);

        const stage = document.createElement("div");
        stage.className = "attachment-viewer-stage";
        stage.dataset.viewerStage = "";

        dialog.append(bar, stage);
        root.appendChild(dialog);
        document.body.appendChild(root);
        document.documentElement.classList.add("attachment-viewer-open");

        let content = null;
        if (kind === "image") {
            content = createImageViewer(stage, name, previewUrl, url);
        } else if (kind === "audio") {
            content = createAudioViewer(stage, name, previewUrl, url);
        } else if (kind === "video") {
            content = createVideoViewer(stage, name, previewUrl, url);
        } else if (kind === "pdf") {
            content = createPdfViewer(stage, name, previewUrl);
        } else if (kind === "text") {
            content = createTextViewer(stage, name, previewUrl, url, sizeBytes);
        } else if (kind === "docx") {
            content = createDocxViewer(stage, name, previewUrl, url);
        } else if (kind === "spreadsheet") {
            content = createSpreadsheetViewer(stage, name, previewUrl, url);
        } else {
            buildFallback(stage, name, url);
        }

        const onKeyDown = (event) => {
            if (event.key === "Escape") {
                event.preventDefault();
                closeViewer();
                return;
            }
            if (kind !== "image" || event.ctrlKey || event.metaKey || event.altKey) {
                return;
            }
            if (event.key === "+" || event.key === "=") {
                event.preventDefault();
                content?.zoomIn?.();
            } else if (event.key === "-" || event.key === "_") {
                event.preventDefault();
                content?.zoomOut?.();
            } else if (event.key === "0") {
                event.preventDefault();
                content?.reset?.();
            }
        };

        const viewer = {
            root,
            dialog,
            previousFocus,
            content,
            image: kind === "image"
                ? { scaleButton, zoomOut, zoomIn }
                : null,
            onKeyDown
        };
        activeViewer = viewer;
        if (kind === "image") {
            zoomOut.disabled = true;
        }

        root.addEventListener("click", (event) => {
            const actionElement = event.target instanceof Element
                ? event.target.closest("[data-viewer-action]")
                : null;
            if (actionElement) {
                const action = actionElement.dataset.viewerAction;
                if (action === "download") {
                    // Deixa o link de download seguir normalmente.
                    return;
                }
                event.preventDefault();
                if (action === "close") {
                    closeViewer();
                } else if (action === "zoom-in") {
                    content?.zoomIn?.();
                } else if (action === "zoom-out") {
                    content?.zoomOut?.();
                } else if (action === "zoom-reset") {
                    content?.reset?.();
                }
                return;
            }
            if (event.target === root) {
                closeViewer();
            }
        });

        document.addEventListener("keydown", onKeyDown, true);

        if (typeof Onda.trapFocus === "function") {
            try {
                Onda.trapFocus(dialog);
            } catch {
                dialog.focus({ preventScroll: true });
            }
        } else {
            dialog.focus({ preventScroll: true });
        }
        closeButton.focus({ preventScroll: true });
    }

    document.addEventListener("click", (event) => {
        if (!(event.target instanceof Element)) {
            return;
        }
        const link = event.target.closest("[data-attachment-viewer]");
        if (!link) {
            return;
        }
        event.preventDefault();
        event.stopPropagation();
        openViewerFromLink(link);
    }, true);

    document.addEventListener("auxclick", (event) => {
        if (event.button !== 1 || !(event.target instanceof Element)) {
            return;
        }
        const link = event.target.closest("[data-attachment-viewer]");
        if (!link) {
            return;
        }
        event.preventDefault();
        openViewerFromLink(link);
    }, true);

    Onda.openAttachmentViewer = (link) => {
        if (link instanceof Element) {
            openViewerFromLink(link);
        }
    };
    Onda.closeAttachmentViewer = closeViewer;
})();
