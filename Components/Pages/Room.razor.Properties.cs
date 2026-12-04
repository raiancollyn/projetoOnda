using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Onda.Models;
using Onda.Services;
using Onda.Components.Shared;

namespace Onda.Components.Pages;

public partial class Room
{
    [Parameter]
    public string Code { get; set; } = string.Empty;


    [SupplyParameterFromQuery(Name = "handoff")]
    public string? Handoff { get; set; }


    private IReadOnlyList<ParticipantView> Shares =>
        _nativeMedia && _jsModule is null
            ? []
            : _room?.Participants
                .Where(p => p.CameraOn || p.ScreenOn)
                .ToArray() ?? [];


    private IReadOnlyList<int> ScreenHeightOptions =>
        BuildHeightOptions([720, 1080, 1440, 2160], _screenCapabilities?.MaxHeight);


    private IReadOnlyList<int> ScreenFrameRateOptions =>
        BuildFrameRateOptions(_screenCapabilities?.MaxFrameRate);


    private IReadOnlyList<int> CameraHeightOptions =>
        BuildHeightOptions([480, 720, 1080, 1440, 2160], _cameraCapabilities?.MaxHeight);


    private IReadOnlyList<int> CameraFrameRateOptions =>
        BuildFrameRateOptions(_cameraCapabilities?.MaxFrameRate);


    private string ScreenCapabilitiesText
    {
        get
        {
            if (_capabilitiesLoading)
            {
                return "Detectando os limites da tela...";
            }

            if (_screenCapabilities is null)
            {
                return "Compartilhe a tela para detectar os limites reais.";
            }

            var prefix = _screenCapabilities.Estimated
                ? "Limite estimado"
                : "Tela atual";
            return $"{prefix}: {_screenCapabilities.Width}×{_screenCapabilities.Height} · até {Math.Round(_screenCapabilities.MaxFrameRate)} fps";
        }
    }


    private string CameraCapabilitiesText
    {
        get
        {
            if (_capabilitiesLoading)
            {
                return "Detectando os limites da câmera...";
            }

            if (_cameraCapabilities is null)
            {
                return "Ligue a câmera para detectar os limites reais.";
            }

            return $"Câmera: até {_cameraCapabilities.MaxWidth}×{_cameraCapabilities.MaxHeight} · {Math.Round(_cameraCapabilities.MaxFrameRate)} fps";
        }
    }


    private ParticipantView? RemoteScreenAudioPeer
    {
        get
        {
            var candidate = FocusedParticipant
                ?? (Shares.Count == 1 ? Shares[0] : null);
            return candidate is { ScreenOn: true, ScreenWithAudio: true } && candidate.Id != Guest.Id
                ? candidate
                : null;
        }
    }


    private ParticipantView? FocusedParticipant =>
        _focusedPeerId is null
            ? null
            : _room?.Participants.FirstOrDefault(p => p.Id == _focusedPeerId);


    private ParticipantView? ActiveSpeaker =>
        _room?.Participants.FirstOrDefault(p => p.Speaking);


    private ParticipantView? PinnedPipParticipant =>
        _pinnedPipPeerId is null
            ? null
            : _room?.Participants.FirstOrDefault(p => p.Id == _pinnedPipPeerId);


    private ParticipantView? PipTarget
    {
        get
        {
            var pinned = PinnedPipParticipant;
            if (pinned is not null)
            {
                return pinned;
            }

            return ActiveSpeaker is { } speaker && speaker.Id != Guest.Id
                ? speaker
                : Shares.FirstOrDefault(p => p.Id != Guest.Id)
                    ?? _room?.Participants.FirstOrDefault(p => p.Id != Guest.Id);
        }
    }


    private bool PipFollowsActiveSpeaker => _pinnedPipPeerId is null;


    private bool IsPipPinned => _pinnedPipPeerId is not null;


    private bool CanPinFocused =>
        FocusedParticipant is { } focused && focused.Id != Guest.Id;


    private bool IsFocusedPinned =>
        FocusedParticipant is { } focused && _pinnedPipPeerId == focused.Id;


    private string PipPinLabel => _pinnedPipPeerId is null
        ? "Fixar no PiP"
        : IsFocusedPinned
            ? "Soltar do PiP"
            : "Fixar esse no PiP";


    private string PipPinIcon => IsFocusedPinned ? "unlock" : "lock";


    private string PipPinTitle
    {
        get
        {
            if (!CanPinFocused)
            {
                return "Seu próprio vídeo ou tela não aparece no seu PiP.";
            }

            if (IsFocusedPinned)
            {
                return "Voltar às alternâncias do PiP";
            }

            return _pinnedPipPeerId is null
                ? "Fixar esta pessoa no PiP"
                : "Fixar este participante no lugar do fixado";
        }
    }


    private bool FocusedHasMedia =>
        FocusedParticipant is { CameraOn: true } or { ScreenOn: true };


    private IReadOnlyList<ParticipantView> OtherShares
    {
        get
        {
            var focused = FocusedParticipant;
            return focused is null ? Shares : Shares.Where(p => p.Id != focused.Id).ToArray();
        }
    }


    private bool StageHasContent => FocusedParticipant is not null || Shares.Count > 0;


    private bool ShowSpotlight => FocusedParticipant is not null;


    private string FocusedStageSubtitle
    {
        get
        {
            var focused = FocusedParticipant;
            if (focused is null)
            {
                return string.Empty;
            }

            if (focused.ScreenOn)
            {
                return $"{focused.Name} está compartilhando a tela.";
            }

            if (focused.CameraOn)
            {
                return $"{focused.Name} está com a câmera ligada.";
            }

            return focused.Speaking
                ? $"{focused.Name} está falando."
                : $"{focused.Name} está em foco.";
        }
    }


    private bool ShowCompanionAppOption =>
        !_nativeMedia &&
        _installContextLoaded &&
        !_installDesktopApp;


    private bool ShowRoomInstallButton => ShowCompanionAppOption;


    private bool ShowMobileInstallOption =>
        ShowCompanionAppOption && _installMobile;


    private bool ShowDesktopInstallOption =>
        ShowCompanionAppOption && !_installMobile;


    private bool ShowWebInstallOption =>
        ShowCompanionAppOption && !_installStandalone;


    private bool CanUseChat => _self is null || !_self.ChatBlocked;


    private bool CanUseMic =>
        _self is null || (!_self.MicBlocked && !IsPunishedNow(_self));


    private bool CanUseCamera =>
        _self is null || (!_self.CameraBlocked && !IsPunishedNow(_self));


    private bool CanUseScreen =>
        _self is null || (!_self.ScreenBlocked && !IsPunishedNow(_self));


    private bool CanUseScreenAudio =>
        _self is null || !_self.ScreenAudioBlocked;


    private ParticipantView? AdminTarget =>
        _moderationTarget is null
            ? null
            : _room?.Participants.FirstOrDefault(p => p.Id == _moderationTarget.Id);


    private string QuietStageSubtitle =>
        _room is null
            ? string.Empty
            : _room.Participants.Count == 1
                ? "A sala está só sua por enquanto. Convide alguém."
                : "A conversa está rolando. Quando alguém compartilhar, aparece aqui.";


    private string RoomUrl
    {
        get
        {
            var publicUrl = Configuration["App:PublicUrl"];
            var baseUri = string.IsNullOrWhiteSpace(publicUrl) ? Nav.BaseUri : publicUrl.TrimEnd('/');
            return $"{baseUri.TrimEnd('/')}/sala/{_room?.Id ?? Code}";
        }
    }


    private string ScreenAudioLabel => !CanUseScreenAudio
        ? "Bloqueado"
        : !_localScreenWithAudio
            ? "Sem áudio"
            : _localScreenAudioEnabled ? "Som" : "Mudo";


    private string ScreenAudioActionLabel => !CanUseScreenAudio
        ? "Som da tela bloqueado pelo administrador"
        : !_localScreenWithAudio
            ? "Áudio da tela indisponível"
            : _localScreenAudioEnabled ? "Silenciar áudio da tela" : "Ativar áudio da tela";


    private string ScreenAudioTitle => !CanUseScreenAudio
        ? "O administrador bloqueou o som da tela."
        : !_localScreenWithAudio
            ? (_isFirefox
                ? "O Firefox não captura áudio da tela. Para transmitir som, use Chrome ou Edge."
                : "Esta transmissão não foi iniciada com áudio. Troque a tela para incluir som.")
            : _localScreenAudioEnabled ? "Silenciar áudio da tela" : "Ativar áudio da tela";


    private string ShareMessage =>
        $"Entre na sala {_room?.Name ?? "Onda"} no Onda. {RoomUrl}";


    private string ShareMessageEncoded => Uri.EscapeDataString(ShareMessage);


    private string ShareUrlEncoded => Uri.EscapeDataString(RoomUrl);


    private string ShareSubjectEncoded =>
        Uri.EscapeDataString($"Convite para {_room?.Name ?? "Onda"}");


    private string WhatsAppShareUrl => $"https://wa.me/?text={ShareMessageEncoded}";


    private string TelegramShareUrl =>
        $"https://t.me/share/url?url={ShareUrlEncoded}&text={ShareMessageEncoded}";


    private string EmailShareUrl =>
        $"mailto:?subject={ShareSubjectEncoded}&body={ShareMessageEncoded}";


    private string FacebookShareUrl =>
        $"https://www.facebook.com/sharer/sharer.php?u={ShareUrlEncoded}";


    private string XShareUrl =>
        $"https://twitter.com/intent/tweet?url={ShareUrlEncoded}&text={ShareMessageEncoded}";


    private string LinkedInShareUrl =>
        $"https://www.linkedin.com/sharing/share-offsite/?url={ShareUrlEncoded}";

}
