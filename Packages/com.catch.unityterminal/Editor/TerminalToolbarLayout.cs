using UnityEngine;

namespace UnityTerminal
{
    // Decides how the terminal toolbar fits the window width. Pure arithmetic, so it can be checked
    // without drawing: the window measures text widths and passes them in.
    // Restart always keeps its width. When the full toolbar does not fit, the font size slider and
    // AutoScroll collapse into a View menu and the shell popup shrinks. AutoScroll shows only with the classic
    // input line; hidden, its width is 0 and it takes no space. The Explorer button stays in both layouts.
    // Status labels are drawn shrinkable, so they give up space before any button does.
    internal struct TerminalToolbarLayout
    {
        public const float ShellPopupWidth = 165, MinShellPopupWidth = 80;
        public const float FontLabelWidth = 55, FontSliderWidth = 130, Gap = 10;
        public const float RestartWidth = 60, NewTabWidth = 24;
        // The Explorer button (a folder icon).
        public const float ExplorerIconWidth = 28;
        // Space the full layout keeps for the status labels before collapsing.
        public const float LabelReserve = 60;
        // Toolbar edge padding and item margins.
        public const float Padding = 12;

        public bool CollapseSettings;
        public float ShellWidth;

        // The new-tab button shows only in the full layout; collapsed, it is an item of the View menu instead,
        // so the narrowest window (300) still fits Restart.
        public static float ButtonsWidth(bool newTabButton)
        {
            return RestartWidth + (newTabButton == true ? NewTabWidth : 0);
        }

        // The AutoScroll button and the gap before it; nothing when the button is hidden.
        private static float AutoScrollSpace(float autoScrollWidth)
        {
            return autoScrollWidth > 0 ? Gap + autoScrollWidth : 0;
        }

        // explorerWidth: the Explorer button, shown in both layouts (collapsed, right after the View menu).
        public static TerminalToolbarLayout Compute(float windowWidth, float autoScrollWidth, float explorerWidth, float viewMenuWidth)
        {
            float available = windowWidth - Padding;
            float full = ShellPopupWidth + Gap + FontLabelWidth + FontSliderWidth + AutoScrollSpace(autoScrollWidth) + Gap + explorerWidth + LabelReserve + Gap + ButtonsWidth(true);
            if (full <= available) return new TerminalToolbarLayout { CollapseSettings = false, ShellWidth = ShellPopupWidth };
            float shell = available - viewMenuWidth - explorerWidth - ButtonsWidth(false) - LabelReserve;
            shell = Mathf.Clamp(shell, MinShellPopupWidth, ShellPopupWidth);
            return new TerminalToolbarLayout { CollapseSettings = true, ShellWidth = shell };
        }

        // Width taken by items that never shrink; must not exceed windowWidth - Padding.
        public float FixedWidth(float autoScrollWidth, float explorerWidth, float viewMenuWidth)
        {
            if (CollapseSettings == true) return ShellWidth + viewMenuWidth + explorerWidth + ButtonsWidth(false);
            return ShellWidth + Gap + FontLabelWidth + FontSliderWidth + AutoScrollSpace(autoScrollWidth) + Gap + explorerWidth + Gap + ButtonsWidth(true);
        }
    }
}
