using System;
using System.Collections.Generic;
using System.Text;
using System.Xml;
using Microsoft.UI;
using TsubameViewer.Core.Infrastructure;
using Windows.UI;

namespace TsubameViewer.Core.Models.EBook;

public static class EBookTextPreview
{
    public static string GetText(string content, int maxCharacters)
    {
        if (maxCharacters <= 0) { return string.Empty; }

        var document = new XmlDocument { XmlResolver = null };
        document.LoadXml(content);
        var body = document.GetElementsByTagName("body", "http://www.w3.org/1999/xhtml");
        var bodyNode = body.Count > 0 ? body[0] : document.GetElementsByTagName("body")[0];
        if (bodyNode == null) { return string.Empty; }

        var text = new StringBuilder();
        int characterCount = 0;
        AppendText(bodyNode, text, maxCharacters, ref characterCount);
        return text.ToString();
    }

    static bool AppendText(XmlNode node, StringBuilder text, int maxCharacters, ref int characterCount)
    {
        if (node.NodeType == XmlNodeType.Element)
        {
            var name = node.LocalName.ToLowerInvariant();
            if (name == "script" || name == "style" || name == "svg" || name == "rt" || name == "rp" || name == "img" || node.Attributes["hidden"] != null)
            {
                return false;
            }

            foreach (XmlNode child in node.ChildNodes)
            {
                if (AppendText(child, text, maxCharacters, ref characterCount)) { return true; }
            }
        }

        if (node.NodeType == XmlNodeType.Text || node.NodeType == XmlNodeType.CDATA || node.NodeType == XmlNodeType.SignificantWhitespace || node.NodeType == XmlNodeType.Whitespace)
        {
            var value = node.Value;
            for (int index = 0; index < value.Length; index++)
            {
                char character = value[index];
                if (char.IsWhiteSpace(character))
                {
                    continue;
                }

                if (characterCount >= maxCharacters) { return true; }
                text.Append(character);
                if (char.IsHighSurrogate(character) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
                {
                    text.Append(value[++index]);
                }

                characterCount++;
                if (characterCount >= maxCharacters) { return true; }
            }
        }
        return false;
    }
}

public sealed class EBookReaderSettings : FlagsRepositoryBase
{
    public static double DefaultRootFontSizeInPixel = 14.0;
    public static double DefaultLetterSpacingInPixel = 0.0;
    public static double DefaultLineHeightInNoUnit = 1.2;
    public static double DefaultRubySizeInPixel = 9.0;


    public EBookReaderSettings()
    {
        _IsReversePageFliping_Scroll = Read(false, nameof(IsReversePageFliping_Scroll));
        _IsReversePageFliping_Button = Read(false, nameof(IsReversePageFliping_Button));
        _isReversePageFliping_Swipe = Read(false, nameof(IsReversePageFliping_Swipe));
        _RootFontSizeInPixel = Read(DefaultRootFontSizeInPixel, nameof(RootFontSizeInPixel));
        _LetterSpacingInPixel = Read(DefaultLetterSpacingInPixel, nameof(LetterSpacingInPixel));
        _LineHeightInNoUnit = Read(DefaultLineHeightInNoUnit, nameof(LineHeightInNoUnit));
        _RubySizeInPixel = Read(DefaultRubySizeInPixel, nameof(RubySizeInPixel));
        _FontFamily = Read(default(string), nameof(FontFamily));
        _RubyFontFamily = Read(default(string), nameof(RubyFontFamily));
        _BackgroundColor = Read<Color>(Colors.Transparent, nameof(BackgroundColor));
        _ForegroundColor = Read<Color>(Colors.Transparent, nameof(ForegroundColor));
        _OverrideWritingMode = Read(WritingMode.Inherit, nameof(OverrideWritingMode));
        _ColumnCount = Read(MinColumnCount, nameof(ColumnCount));
        _MaxWidth = Read(1280.0d, nameof(MaxWidth));
        _MaxHeight = Read(720.0d, nameof(MaxHeight));
        _isForceResetStylingInHeadElement = Read(false, nameof(IsForceResetStylingInHeadElement));
        _isPrepareNextPageEnabled = Read(true, nameof(IsPrepareNextPageEnabled));
    }

    private bool _IsReversePageFliping_Scroll;
    public bool IsReversePageFliping_Scroll
    {
        get { return _IsReversePageFliping_Scroll; }
        set { SetProperty(ref _IsReversePageFliping_Scroll, value); }
    }


    private bool _IsReversePageFliping_Button;
    public bool IsReversePageFliping_Button
    {
        get { return _IsReversePageFliping_Button; }
        set { SetProperty(ref _IsReversePageFliping_Button, value); }
    }

    bool _isReversePageFliping_Swipe;
    public bool IsReversePageFliping_Swipe
    {
        get { return _isReversePageFliping_Swipe; }
        set { SetProperty(ref _isReversePageFliping_Swipe, value); }
    }

    private double _RootFontSizeInPixel;
    public double RootFontSizeInPixel
    {
        get { return _RootFontSizeInPixel; }
        set { SetProperty(ref _RootFontSizeInPixel, value); }
    }

    private double _LetterSpacingInPixel;
    public double LetterSpacingInPixel
    {
        get { return _LetterSpacingInPixel; }
        set { SetProperty(ref _LetterSpacingInPixel, value); }
    }

    private double _LineHeightInNoUnit;
    public double LineHeightInNoUnit
    {
        get { return _LineHeightInNoUnit; }
        set { SetProperty(ref _LineHeightInNoUnit, value); }
    }

    private double _RubySizeInPixel;
    public double RubySizeInPixel
    {
        get { return _RubySizeInPixel; }
        set { SetProperty(ref _RubySizeInPixel, value); }
    }

    private string _FontFamily;
    public string FontFamily
    {
        get { return _FontFamily; }
        set { SetProperty(ref _FontFamily, value); }
    }


    private string _RubyFontFamily;
    public string RubyFontFamily
    {
        get { return _RubyFontFamily; }
        set { SetProperty(ref _RubyFontFamily, value); }
    }

    private Color _BackgroundColor;
    public Color BackgroundColor
    {
        get { return _BackgroundColor; }
        set { SetProperty(ref _BackgroundColor, value); }
    }

    private Color _ForegroundColor;
    public Color ForegroundColor
    {
        get { return _ForegroundColor; }
        set { SetProperty(ref _ForegroundColor, value); }
    }


    private WritingMode _OverrideWritingMode;
    public WritingMode OverrideWritingMode
    {
        get { return _OverrideWritingMode; }
        set { SetProperty(ref _OverrideWritingMode, value); }
    }

    public const int MaxColumnCount = 10;
    public const int MinColumnCount = 1;

    private int _ColumnCount;
    public int ColumnCount
    {
        get => _ColumnCount;
        set => SetProperty(ref _ColumnCount, Math.Clamp(value, MinColumnCount, MaxColumnCount));
    }


    private double _MaxWidth;
    public double MaxWidth
    {
        get => _MaxWidth;
        set => SetProperty(ref _MaxWidth, Math.Clamp(value, 0.0, 100000.0));
    }

    private double _MaxHeight;
    public double MaxHeight
    {
        get => _MaxHeight;
        set => SetProperty(ref _MaxHeight, double.IsNaN(value) ? value : Math.Clamp(value, 0.0, 100000.0));
    }

    bool _isForceResetStylingInHeadElement;
    public bool IsForceResetStylingInHeadElement
    {
        get { return _isForceResetStylingInHeadElement; }
        set { SetProperty(ref _isForceResetStylingInHeadElement, value); }
    }

    bool _isPrepareNextPageEnabled;
    public bool IsPrepareNextPageEnabled
    {
        get { return _isPrepareNextPageEnabled; }
        set { SetProperty(ref _isPrepareNextPageEnabled, value); }
    }
}


public enum WritingMode
{
    Inherit,
    Horizontal_TopToBottom,
    Vertical_RightToLeft,
    Vertical_LeftToRight,    
}
