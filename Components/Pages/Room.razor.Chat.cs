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
    private void HandleChatChanged(string roomId)
    {
        if (_disposed || !_joined || !string.Equals(roomId, Code, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _ = InvokeAsync(() =>
        {
            if (_disposed || !_joined || _room is null)
            {
                return;
            }

            ApplyChatMessages(Rooms.GetChatMessages(Code));
            StateHasChanged();
        });
    }


    private void ApplyChatMessages(IReadOnlyList<ChatMessageView> messages)
    {
        var hadCursor = !string.IsNullOrEmpty(_lastMessageId);
        var newMessages = new List<ChatMessageView>();
        if (messages.Count > 0)
        {
            var previousIndex = string.IsNullOrEmpty(_lastMessageId)
                ? -2
                : FindMessageIndex(messages, _lastMessageId);

            if (previousIndex >= 0)
            {
                newMessages.AddRange(messages.Skip(previousIndex + 1));
            }
            else if (previousIndex == -2)
            {
                newMessages.AddRange(messages);
            }
            else
            {
                newMessages.AddRange(messages);
            }
        }

        _messages = messages;
        _lastMessageId = messages.Count > 0 ? messages[^1].Id : null;

        if (_room is null || _self is null)
        {
            return;
        }

        var unreadCandidates = newMessages
            .Where(m => !m.IsSystem && m.SenderId != Guest.Id)
            .Count();

        if (hadCursor)
        {
            var incoming = newMessages
                .Where(m => !m.IsSystem && m.SenderId != Guest.Id)
                .ToArray();
            if (incoming.Length > 0)
            {
                PlayRoomSound("message");
                foreach (var message in incoming.TakeLast(5))
                {
                    NotifyChat(message);
                }
            }
        }

        if (unreadCandidates > 0)
        {
            if (_showChat)
            {
                _scrollChatPending = true;
            }
            else
            {
                _unreadChat += unreadCandidates;
            }
        }
        else if (newMessages.Count > 0 && _showChat)
        {
            _scrollChatPending = true;
        }
    }


    private static int FindMessageIndex(IReadOnlyList<ChatMessageView> messages, string messageId)
    {
        for (var i = 0; i < messages.Count; i++)
        {
            if (messages[i].Id == messageId)
            {
                return i;
            }
        }

        return -1;
    }


    private void OpenChat()
    {
        _showChat = true;
        _panelOpen = true;
        _unreadChat = 0;
        _scrollChatPending = true;
    }


    private void OpenPeople()
    {
        _showChat = false;
        _panelOpen = true;
    }


    private void ClosePanel()
    {
        _panelOpen = false;
        _showChat = false;
    }


    private void ToggleVolumePanel(string peerId)
    {
        _volumePeerId = _volumePeerId == peerId ? null : peerId;
    }


    private async Task SendChatAsync()
    {
        if (_chatSending || _room is null)
        {
            return;
        }

        _chatError = null;
        if (!InputRules.TryNormalizeChat(_chatDraft, out _, out var validationError))
        {
            _chatError = validationError;
            return;
        }

        _chatSending = true;
        try
        {
            if (Rooms.SendChatMessage(Code, Guest.Id, _chatDraft, out var error))
            {
                _chatDraft = string.Empty;
                _scrollChatPending = true;
                _unreadChat = 0;
            }
            else
            {
                _chatError = error ?? "Não foi possível enviar a mensagem.";
            }
        }
        finally
        {
            _chatSending = false;
            StateHasChanged();
        }
    }


    private async Task ScrollChatAsync()
    {
        if (!_scrollChatPending)
        {
            return;
        }

        _scrollChatPending = false;
        if (!_showChat || _chatPanel is null)
        {
            return;
        }

        await _chatPanel.ScrollToBottomAsync();
    }

}
