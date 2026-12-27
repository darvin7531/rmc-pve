using Content.Client.Stylesheets;
using Content.Shared.Chat;
using Content.Shared.Radio;
using Robust.Client.UserInterface.Controls;

namespace Content.Client.UserInterface.Systems.Chat.Controls;

public sealed class ChannelSelectorItemButton : Button
{
    public readonly ChatSelectChannel Channel;

    public bool IsHidden => Parent == null;

    public ChannelSelectorItemButton(ChatSelectChannel selector)
    {
        Channel = selector;
        AddStyleClass(StyleNano.StyleClassChatChannelSelectorButton);

        UpdateLabel(null);
    }

    internal void UpdateLabel(RadioChannelPrototype? radio)
    {
        Text = radio?.LocalizedName ?? ChannelSelectorButton.ChannelSelectorName(Channel);
        var prefix = ChatUIController.ChannelPrefixes[Channel];

        if (prefix != default)
            Text = Loc.GetString("hud-chatbox-select-name-prefixed", ("name", Text), ("prefix", prefix));
    }
}
