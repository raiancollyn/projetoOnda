(function () {
    "use strict";
    const Onda = window.OndaModules = window.OndaModules || {};

    const pipTonePalette = [
        "#ff826a",
        "#6ed9be",
        "#a6a7ff",
        "#ffd47c",
        "#8ecdf4",
        "#ef9bc4"
    ];


    function supportsDesktopPip() {
        return Boolean(window.ondaDesktop?.openPip &&
            window.ondaDesktop?.sendPipFrame &&
            window.ondaDesktop?.closePip);
    }

    function normalizePipTarget(target) {
        if (!target || typeof target !== "object" || !target.id) {
            return null;
        }

        return {
            id: String(target.id),
            name: String(target.name || "Onda"),
            tone: Number.isFinite(Number(target.tone)) ? Number(target.tone) : 0,
            speaking: Boolean(target.speaking),
            follow: Boolean(target.follow),
            selfId: target.selfId ? String(target.selfId) : ""
        };
    }

    function pipSpeakingCard(selfId) {
        return Array.from(document.querySelectorAll(
            ".person-card.is-speaking[data-peer-id], .people-row.is-speaking[data-peer-id]"
        )).find((card) => !selfId || card.dataset.peerId !== selfId) || null;
    }

    function pipTargetFromCard(card) {
        if (!card) {
            return null;
        }

        const avatar = card.querySelector(".avatar");
        const toneClass = Array.from(avatar?.classList || [])
            .find((name) => name.startsWith("tone-"));
        const tone = toneClass ? Number(toneClass.slice(5)) : 0;
        const nameNode = card.querySelector(".person-copy h2 > span") ||
            card.querySelector(".people-name");
        const name = (nameNode?.textContent || "Onda").trim().replace(/\s*você\s*$/i, "");

        return {
            id: card.dataset.peerId,
            name,
            tone: Number.isFinite(tone) ? tone : 0,
            speaking: true,
            follow: true
        };
    }

    function pipInitials(name) {
        const parts = String(name || "Onda").trim().split(/\s+/).filter(Boolean);
        if (parts.length === 0) {
            return "O";
        }
        if (parts.length === 1) {
            return parts[0].slice(0, 2).toUpperCase();
        }
        const first = parts[0][0];
        const last = parts[parts.length - 1][0];
        return (/\d/.test(last) ? first : `${first}${last}`).toUpperCase();
    }

    function pipVideoFor(peerId) {
        const videos = Array.from(document.querySelectorAll("video[data-peer-id]"))
            .filter((video) => video.dataset.peerId === peerId &&
                video.__ondaLiveKitTrack &&
                video.videoWidth > 0 &&
                video.videoHeight > 0);

        return videos.find((video) => video.dataset.mediaKind === "screen") ||
            videos.find((video) => video.dataset.mediaKind !== "screen") ||
            videos[0] ||
            null;
    }

    function drawPipMic(context, x, y, size, color) {
        const capsuleWidth = size * 0.34;
        const capsuleTop = y - size * 0.3;
        const capsuleBottom = y + size * 0.05;

        context.save();
        context.fillStyle = color;
        context.strokeStyle = color;
        context.lineWidth = Math.max(1, size * 0.1);
        context.lineCap = "round";

        context.beginPath();
        context.arc(x, capsuleTop, capsuleWidth / 2, Math.PI, 0);
        context.lineTo(x + capsuleWidth / 2, capsuleBottom);
        context.arc(x, capsuleBottom, capsuleWidth / 2, 0, Math.PI);
        context.closePath();
        context.fill();

        context.beginPath();
        context.arc(x, y + size * 0.02, size * 0.36, 0.08 * Math.PI, 0.92 * Math.PI);
        context.stroke();

        context.beginPath();
        context.moveTo(x, y + size * 0.38);
        context.lineTo(x, y + size * 0.62);
        context.moveTo(x - size * 0.24, y + size * 0.62);
        context.lineTo(x + size * 0.24, y + size * 0.62);
        context.stroke();
        context.restore();
    }

    function drawPipAvatar(context, width, height, target) {
        const tone = pipTonePalette[Math.abs(target.tone) % pipTonePalette.length];
        const gradient = context.createLinearGradient(0, 0, width, height);
        gradient.addColorStop(0, "#10231d");
        gradient.addColorStop(1, "#07110e");
        context.fillStyle = gradient;
        context.fillRect(0, 0, width, height);

        context.globalAlpha = 0.2;
        context.fillStyle = tone;
        context.beginPath();
        context.arc(width * 0.82, height * 0.18, width * 0.32, 0, Math.PI * 2);
        context.fill();
        context.beginPath();
        context.arc(width * 0.18, height * 0.88, width * 0.28, 0, Math.PI * 2);
        context.fill();
        context.globalAlpha = 1;

        const centerX = width / 2;
        const centerY = height * 0.39;
        const radius = Math.min(width, height) * 0.16;
        context.beginPath();
        context.arc(centerX, centerY, radius, 0, Math.PI * 2);
        context.fillStyle = tone;
        context.fill();

        if (target.speaking) {
            context.save();
            context.beginPath();
            context.arc(centerX, centerY, radius + 7, 0, Math.PI * 2);
            context.strokeStyle = "rgba(205, 242, 124, 0.84)";
            context.lineWidth = 3;
            context.shadowColor = "rgba(205, 242, 124, 0.45)";
            context.shadowBlur = 18;
            context.stroke();
            context.restore();
        }

        context.fillStyle = "#10231d";
        context.font = `700 ${Math.round(radius * 0.72)}px "DM Sans", "Segoe UI", sans-serif`;
        context.textAlign = "center";
        context.textBaseline = "middle";
        context.fillText(pipInitials(target.name), centerX, centerY + 1);

        context.fillStyle = "#f0ece5";
        context.font = `700 ${Math.round(width * 0.055)}px "DM Sans", "Segoe UI", sans-serif`;
        context.fillText(target.name, centerX, height * 0.66, width * 0.82);

        const statusText = target.speaking ? "Falando agora" : "Em foco";
        const statusColor = target.speaking ? "#cdf27c" : "rgba(240, 236, 229, 0.62)";
        const statusFont = `600 ${Math.round(width * 0.03)}px "DM Sans", "Segoe UI", sans-serif`;
        const micSize = width * 0.024;
        const micGap = width * 0.009;
        context.font = statusFont;
        const statusWidth = context.measureText(statusText).width;
        const groupWidth = micSize + micGap + statusWidth;
        const groupStart = centerX - groupWidth / 2;
        const statusY = height * 0.765;
        drawPipMic(context, groupStart + micSize / 2, statusY - 1, micSize, statusColor);
        context.fillStyle = statusColor;
        context.font = statusFont;
        context.textAlign = "left";
        context.fillText(statusText, groupStart + micSize + micGap, statusY + 1);

        if (target.speaking) {
            const barWidth = width * 0.012;
            const gap = width * 0.012;
            const baseY = height * 0.875;
            const heights = [0.035, 0.055, 0.075, 0.05, 0.03];
            const total = heights.length * barWidth + (heights.length - 1) * gap;
            let x = centerX - total / 2;
            context.fillStyle = "#cdf27c";
            heights.forEach((ratio, index) => {
                const barHeight = height * ratio * (index % 2 === 0 ? 1 : 0.72);
                context.fillRect(x, baseY - barHeight, barWidth, barHeight);
                x += barWidth + gap;
            });
        }
    }

    function drawPipVideo(context, width, height, video, target) {
        const sourceWidth = video.videoWidth;
        const sourceHeight = video.videoHeight;
        const scale = Math.max(width / sourceWidth, height / sourceHeight);
        const drawWidth = sourceWidth * scale;
        const drawHeight = sourceHeight * scale;
        const x = (width - drawWidth) / 2;
        const y = (height - drawHeight) / 2;
        context.drawImage(video, x, y, drawWidth, drawHeight);

        const gradient = context.createLinearGradient(0, height * 0.62, 0, height);
        gradient.addColorStop(0, "rgba(7, 17, 14, 0)");
        gradient.addColorStop(1, "rgba(7, 17, 14, 0.82)");
        context.fillStyle = gradient;
        context.fillRect(0, height * 0.58, width, height * 0.42);

        context.textAlign = "left";
        context.textBaseline = "alphabetic";
        context.fillStyle = "#f0ece5";
        context.font = `700 ${Math.round(width * 0.045)}px "DM Sans", "Segoe UI", sans-serif`;
        context.fillText(target.name, width * 0.05, height * 0.9, width * 0.7);

        context.fillStyle = "#cdf27c";
        context.font = `600 ${Math.round(width * 0.028)}px "DM Sans", "Segoe UI", sans-serif`;
        context.fillText("Transmitindo", width * 0.05, height * 0.96);
    }

    function pipSpeaking(peerId) {
        const escaped = typeof CSS !== "undefined" && CSS.escape
            ? CSS.escape(peerId)
            : String(peerId).replace(/"/g, '\\"');
        if (document.querySelector(`.person-card[data-peer-id="${escaped}"].is-speaking`) ||
            document.querySelector(`.people-row[data-peer-id="${escaped}"].is-speaking`) ||
            document.querySelector(`.focus-avatar-card[data-peer-id="${escaped}"].is-speaking`)) {
            return true;
        }
        if (document.querySelector(`.person-card[data-peer-id="${escaped}"]`) ||
            document.querySelector(`.people-row[data-peer-id="${escaped}"]`) ||
            document.querySelector(`.focus-avatar-card[data-peer-id="${escaped}"]`)) {
            return false;
        }
        return null;
    }

    function drawPipFrame(session) {
        const context = session.canvas.getContext("2d");
        if (!context) {
            return;
        }

        const { width, height } = session.canvas;
        if (session.follow) {
            const now = performance.now();
            if (!session.lastRotation || now - session.lastRotation >= 1000) {
                session.lastRotation = now;
                const speakingCard = pipSpeakingCard(session.selfId);
                if (speakingCard) {
                    const nextTarget = pipTargetFromCard(speakingCard);
                    if (nextTarget && nextTarget.id && nextTarget.id !== session.target?.id) {
                        session.target = nextTarget;
                        if (typeof Onda.refreshStageVideos === "function") {
                            Onda.refreshStageVideos();
                        }
                    }
                }
            }
        }

        const target = session.target;
        if (target) {
            const liveSpeaking = pipSpeaking(target.id);
            if (liveSpeaking !== null) {
                target.speaking = liveSpeaking;
            }
        }
        const video = target ? pipVideoFor(target.id) : null;
        if (video) {
            drawPipVideo(context, width, height, video, target);
        } else if (target) {
            drawPipAvatar(context, width, height, target);
        }
    }

    Onda.pipRender = Object.freeze({
        supportsDesktopPip,
        normalizePipTarget,
        pipSpeakingCard,
        pipTargetFromCard,
        pipInitials,
        pipVideoFor,
        drawPipMic,
        drawPipAvatar,
        drawPipVideo,
        pipSpeaking,
        drawPipFrame
    });
})();
