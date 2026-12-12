(() => {
    const Onda = window.OndaModules = window.OndaModules || {};
    const maxBytes = 1024 * 1024 * 1024;
    let dotnetRef = null;

    Onda.registerAttachmentUploader = (ref) => {
        dotnetRef = ref || null;
    };

    Onda.openChatFilePicker = () => {
        const input = document.querySelector("[data-chat-file-input]");
        if (input) {
            input.click();
        }
    };

    function notifyUploaded(fileName) {
        if (!dotnetRef) {
            return;
        }

        dotnetRef.invokeMethodAsync("OnAttachmentUploaded", fileName).catch(() => {
            // A mensagem chega pelo chat mesmo sem o retorno.
        });
    }

    function notifyFailed(message) {
        if (!dotnetRef) {
            return;
        }

        dotnetRef.invokeMethodAsync("OnAttachmentUploadFailed", message || "").catch(() => {
        });
    }

    function formatBytes(bytes) {
        if (bytes >= 1024 * 1024 * 1024) {
            return `${(bytes / (1024 * 1024 * 1024)).toFixed(1)} GB`;
        }
        if (bytes >= 1024 * 1024) {
            return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
        }
        if (bytes >= 1024) {
            return `${(bytes / 1024).toFixed(1)} KB`;
        }
        return `${bytes} B`;
    }

    async function uploadFile(input) {
        const file = input.files && input.files[0];
        input.value = "";
        if (!file) {
            return;
        }

        const panel = input.closest(".chat-panel");
        const box = panel?.querySelector("[data-chat-upload]");
        const progress = panel?.querySelector("[data-chat-upload-progress]");
        const label = panel?.querySelector("[data-chat-upload-label]");
        const roomCode = input.dataset.roomCode || "";
        if (!roomCode) {
            return;
        }

        if (file.size > maxBytes) {
            notifyFailed(`O arquivo passa do limite de ${formatBytes(maxBytes)}.`);
            return;
        }

        if (box) {
            box.hidden = false;
        }
        if (progress) {
            progress.value = 0;
        }
        if (label) {
            label.textContent = `Enviando ${file.name} (${formatBytes(file.size)})`;
        }

        const xhr = new XMLHttpRequest();
        xhr.open("POST", `/api/rooms/${encodeURIComponent(roomCode)}/attachments`);
        xhr.setRequestHeader("Content-Type", file.type || "application/octet-stream");
        xhr.setRequestHeader("X-Onda-File-Name", encodeURIComponent(file.name));

        xhr.upload.onprogress = (event) => {
            if (!event.lengthComputable || !progress) {
                return;
            }

            const percent = Math.max(1, Math.round((event.loaded / event.total) * 100));
            progress.value = percent;
        };

        xhr.onerror = () => {
            if (box) {
                box.hidden = true;
            }
            notifyFailed("A conexão caiu durante o envio do arquivo.");
        };

        xhr.onabort = () => {
            if (box) {
                box.hidden = true;
            }
        };

        xhr.onload = () => {
            if (box) {
                box.hidden = true;
            }

            if (xhr.status >= 200 && xhr.status < 300) {
                notifyUploaded(file.name);
                return;
            }

            let message = "Não foi possível enviar o arquivo.";
            try {
                const body = JSON.parse(xhr.responseText || "{}");
                if (body.error) {
                    message = body.error;
                }
            } catch {
                // Mantém a mensagem genérica.
            }

            if (xhr.status === 413) {
                message = `O arquivo passa do limite de ${formatBytes(maxBytes)}.`;
            } else if (xhr.status === 429) {
                message = "Muitos envios em pouco tempo. Aguarde alguns minutos.";
            } else if (xhr.status === 401 || xhr.status === 403) {
                message = "Sua sessão na sala expirou. Recarregue a página.";
            }

            notifyFailed(message);
        };

        xhr.send(file);
    }

    document.addEventListener("change", (event) => {
        const input = event.target;
        if (input instanceof HTMLInputElement && input.matches("[data-chat-file-input]")) {
            void uploadFile(input);
        }
    });
})();
