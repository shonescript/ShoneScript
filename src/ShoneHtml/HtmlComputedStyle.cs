// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Globalization;
using AngleSharp.Dom;

namespace ShoneHtml;

/// <summary>
/// 把布局使用的 <see cref="HtmlStyle"/> 序列化为 CSSOM 计算值。
/// 规则：长度一律输出 px；颜色输出 rgb()/rgba()；未被布局建模的属性保留级联声明值。
/// </summary>
internal static class HtmlComputedStyle
{
    internal static void Write(IDictionary<string, string> values, in HtmlStyle style, IElement element,
        double percentBasis, double rootFont, HtmlDomRect? usedBox)
    {
        var font = style.Text.FontSize;
        double Resolve(CssLength length) => length.Resolve(percentBasis, font, rootFont);
        string Px(double value) => value.ToString("0.###", CultureInfo.InvariantCulture) + "px";
        string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        string? Optional(CssLength? length) => length is { } value ? Px(Resolve(value)) : null;
        string Edge(CssLength length) => Px(Resolve(length));

        values["display"] = style.Display switch
        {
            HtmlDisplay.Inline => "inline",
            HtmlDisplay.InlineBlock => "inline-block",
            HtmlDisplay.None => "none",
            HtmlDisplay.Flex => "flex",
            HtmlDisplay.InlineFlex => "inline-flex",
            HtmlDisplay.Grid => "grid",
            HtmlDisplay.InlineGrid => "inline-grid",
            _ => "block"
        };
        values["position"] = style.Position switch
        {
            HtmlPosition.Relative => "relative",
            HtmlPosition.Absolute => "absolute",
            HtmlPosition.Fixed => "fixed",
            _ => "static"
        };
        values["visibility"] = style.Visible ? "visible" : "hidden";
        values["opacity"] = Number(style.Opacity);
        values["box-sizing"] = style.BorderBox ? "border-box" : "content-box";
        values["white-space"] = style.WhiteSpace switch
        {
            HtmlWhiteSpace.NoWrap => "nowrap",
            HtmlWhiteSpace.Pre => "pre",
            HtmlWhiteSpace.PreWrap => "pre-wrap",
            _ => "normal"
        };
        values["overflow-x"] = Overflow(style.OverflowX);
        values["overflow-y"] = Overflow(style.OverflowY);
        values["z-index"] = style.ZIndex is { } z ? z.ToString(CultureInfo.InvariantCulture) : "auto";

        values["margin-top"] = Edge(style.Margin.Top);
        values["margin-right"] = Edge(style.Margin.Right);
        values["margin-bottom"] = Edge(style.Margin.Bottom);
        values["margin-left"] = Edge(style.Margin.Left);
        values["padding-top"] = Edge(style.Padding.Top);
        values["padding-right"] = Edge(style.Padding.Right);
        values["padding-bottom"] = Edge(style.Padding.Bottom);
        values["padding-left"] = Edge(style.Padding.Left);

        var border = style.HasBorder ? Resolve(style.BorderWidth) : 0;
        values["border-top-width"] = Px(border);
        values["border-right-width"] = Px(border);
        values["border-bottom-width"] = Px(border);
        values["border-left-width"] = Px(border);
        var borderStyle = style.HasBorder ? style.BorderStyle : HtmlBorderStyle.None;
        values["border-top-style"] = BorderStyleName(borderStyle);
        values["border-right-style"] = BorderStyleName(borderStyle);
        values["border-bottom-style"] = BorderStyleName(borderStyle);
        values["border-left-style"] = BorderStyleName(borderStyle);
        var borderColor = style.HasBorder ? Color(style.BorderColor ?? style.Text.Color) : Color(style.Text.Color);
        values["border-top-color"] = borderColor;
        values["border-right-color"] = borderColor;
        values["border-bottom-color"] = borderColor;
        values["border-left-color"] = borderColor;
        // 圆角为百分比时计算值仍是百分比（Chromium 不按盒宽换算），因此保留级联声明值。
        if (style.BorderRadius is { Unit: not CssUnit.Percent } radius)
        {
            var value = Px(Resolve(radius));
            values["border-top-left-radius"] = value;
            values["border-top-right-radius"] = value;
            values["border-bottom-right-radius"] = value;
            values["border-bottom-left-radius"] = value;
        }

        values["color"] = Color(style.Text.Color);
        values["background-color"] = style.Background is { } background ? Color(background) : "rgba(0, 0, 0, 0)";
        if (style.Text.FontFamily is { Length: > 0 } family) values["font-family"] = family;
        values["font-size"] = Px(font);
        values["font-weight"] = style.Text.Bold ? "700" : "400";
        values["font-style"] = style.Text.Italic ? "italic" : "normal";
        values["line-height"] = style.LineHeight is { } lineHeight ? Px(Resolve(lineHeight)) : "normal";

        // 计算宽高：优先使用布局实测的内容盒，否则退回声明值（与 Chromium 对 auto 的处理一致）。
        if (usedBox is { } box)
        {
            var horizontal = Resolve(style.Padding.Left) + Resolve(style.Padding.Right) + (style.HasBorder ? 2 * border : 0);
            var vertical = Resolve(style.Padding.Top) + Resolve(style.Padding.Bottom) + (style.HasBorder ? 2 * border : 0);
            var width = Math.Max(0, box.Width - (style.BorderBox ? 0 : horizontal));
            var height = Math.Max(0, box.Height - (style.BorderBox ? 0 : vertical));
            values["width"] = Px(width);
            values["height"] = Px(height);
        }
        else
        {
            if (Optional(style.Width) is { } width) values["width"] = width;
            if (Optional(style.Height) is { } height) values["height"] = height;
        }
        if (Optional(style.MinWidth) is { } minWidth) values["min-width"] = minWidth;
        if (Optional(style.MaxWidth) is { } maxWidth) values["max-width"] = maxWidth;
        if (Optional(style.MinHeight) is { } minHeight) values["min-height"] = minHeight;
        if (Optional(style.MaxHeight) is { } maxHeight) values["max-height"] = maxHeight;

        if (style.Position != HtmlPosition.Static)
        {
            if (Optional(style.Left) is { } left) values["left"] = left;
            if (Optional(style.Right) is { } right) values["right"] = right;
            if (Optional(style.Top) is { } top) values["top"] = top;
            if (Optional(style.Bottom) is { } bottom) values["bottom"] = bottom;
        }

        values["flex-grow"] = Number(style.FlexGrow);
        values["flex-shrink"] = Number(style.FlexShrink);
        values["flex-direction"] = style.FlexColumn
            ? style.FlexReverse ? "column-reverse" : "column"
            : style.FlexReverse ? "row-reverse" : "row";
        values["flex-wrap"] = style.FlexWrap ? style.FlexWrapReverse ? "wrap-reverse" : "wrap" : "nowrap";
        values["order"] = style.Order.ToString(CultureInfo.InvariantCulture);
        if (style.FlexBasis is { } basis) values["flex-basis"] = Px(Resolve(basis));
        values["justify-content"] = Align(style.JustifyContent, flex: true);
        values["align-items"] = Align(style.AlignItems, flex: true);
        values["align-self"] = Align(style.AlignSelf, flex: true);
        values["row-gap"] = Edge(style.RowGap);
        values["column-gap"] = Edge(style.ColumnGap);
        values["gap"] = Edge(style.RowGap) + " " + Edge(style.ColumnGap);
        if (style.GridColumns is { } columns && columns.All(track => track.Fraction == 0 && track.Length is not null))
            values["grid-template-columns"] = string.Join(' ', columns.Select(track => Px(Resolve(track.Length!.Value))));
        if (style.GridRows is { } rows && rows.All(track => track.Fraction == 0 && track.Length is not null))
            values["grid-template-rows"] = string.Join(' ', rows.Select(track => Px(Resolve(track.Length!.Value))));
        values["grid-column-start"] = style.GridColumn > 0 ? style.GridColumn.ToString(CultureInfo.InvariantCulture) : "auto";
        values["grid-row-start"] = style.GridRow > 0 ? style.GridRow.ToString(CultureInfo.InvariantCulture) : "auto";
    }

    private static string Overflow(HtmlOverflow value) => value switch
    {
        HtmlOverflow.Hidden => "hidden",
        HtmlOverflow.Clip => "clip",
        HtmlOverflow.Auto => "auto",
        HtmlOverflow.Scroll => "scroll",
        _ => "visible"
    };

    private static string Align(HtmlAlign value, bool flex) => value switch
    {
        HtmlAlign.Start => flex ? "flex-start" : "start",
        HtmlAlign.Center => "center",
        HtmlAlign.End => flex ? "flex-end" : "end",
        HtmlAlign.Stretch => "stretch",
        HtmlAlign.SpaceBetween => "space-between",
        HtmlAlign.SpaceAround => "space-around",
        HtmlAlign.SpaceEvenly => "space-evenly",
        _ => "normal"
    };

    private static string BorderStyleName(HtmlBorderStyle style) => style switch
    {
        HtmlBorderStyle.Solid => "solid",
        HtmlBorderStyle.Dashed => "dashed",
        HtmlBorderStyle.Dotted => "dotted",
        HtmlBorderStyle.Double => "double",
        HtmlBorderStyle.Groove => "groove",
        HtmlBorderStyle.Ridge => "ridge",
        HtmlBorderStyle.Inset => "inset",
        HtmlBorderStyle.Outset => "outset",
        _ => "none"
    };

    private static string Color(Color value) => value.A >= 255
        ? string.Create(CultureInfo.InvariantCulture, $"rgb({value.R}, {value.G}, {value.B})")
        : string.Create(CultureInfo.InvariantCulture,
            $"rgba({value.R}, {value.G}, {value.B}, {(value.A / 255d).ToString("0.###", CultureInfo.InvariantCulture)})");
}
