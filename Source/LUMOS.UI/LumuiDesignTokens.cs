namespace LUMOS.UI;

/// <summary>
/// Authoritative LUMUI 1.0 design-token specification for typography, spacing, sizing,
/// and semantic Font Awesome 7 Pro iconography across LUMOS Shell and all standalone apps.
/// Keeps every screen visually cohesive while preserving the editorial LUMUI aesthetic.
/// </summary>
public static class LumuiDesignTokens
{
    public static class Typography
    {
        public const Single HeroTitleDp = 44.0f;
        public const Single PageTitleDp = 31.0f;
        public const Single SubPageTitleDp = 28.0f;
        public const Single PivotActiveDp = 19.0f;
        public const Single PivotInactiveDp = 17.0f;
        public const Single SectionKickerDp = 10.0f;
        public const Single CardTitleDp = 16.0f;
        public const Single RowTitleDp = 14.5f;
        public const Single RowSubtitleDp = 11.5f;
        public const Single BodyDp = 13.5f;
        public const Single ButtonDp = 13.0f;
        public const Single CaptionDp = 10.5f;
        public const Single AppBarLabelDp = 9.5f;
        public const Single MonoDp = 12.5f;
    }

    public static class Spacing
    {
        public const Single StatusBarHeightDp = 26.0f;
        public const Single PageMarginDp = 18.0f;
        public const Single HeaderHeightDp = 64.0f;
        public const Single PivotHeightDp = 38.0f;
        public const Single SectionGapDp = 18.0f;
        public const Single RowGapDp = 7.0f;
        public const Single CardPadDp = 14.0f;
        public const Single RowHeightDp = 58.0f;
        public const Single CompactRowHeightDp = 48.0f;
        public const Single ButtonHeightDp = 44.0f;
        public const Single AppBarHeightDp = 58.0f;
        public const Single AccentRuleDp = 3.0f;
        public const Single CircleActionRadiusDp = 17.0f;
        public const Single CircleActionCenterOffsetDp = 36.0f;
        public const Single CircleActionGapDp = 12.0f;
        public const Single CircleActionIconDp = 13.5f;
    }

    /// <summary>
    /// Canonical generic LUMUI 1.0 Start Tile design tokens — guarantees every tile on every page
    /// (Calendar, Music, Photos, Weather, Battery, Clock, Maps, Compass, Calculator, etc.)
    /// shares the exact same typography, sizing, spacing, and color hierarchy.
    /// </summary>
    public static class StartTile
    {
        public const Int32 TitleFont = 6;              // Editorial Light
        public const Single TitleDp = 19.0f;
        public const Single InsetDp = 14.0f;
        public const Single TitleBaselineDp = 30.0f;
        public const Single GlyphDp = 16.0f;

        public const Int32 HeroEyebrowFont = 1;        // Semibold/Bold
        public const Single HeroEyebrowDp = 11.0f;
        public const Int32 HeroHeadlineFont = 6;       // Editorial Light
        public const Single HeroHeadlineDp = 34.0f;
        public const Int32 HeroSubtitleFont = 0;       // Regular
        public const Single HeroSubtitleDp = 13.5f;

        public const Int32 PrimaryFont = 1;            // Bold
        public const Single PrimaryDp = 12.5f;
        public const Int32 SecondaryFont = 0;          // Regular
        public const Single SecondaryDp = 12.0f;

        public const Int32 SmallValueFont = 6;
        public const Int32 SmallLabelFont = 1;
        public const Single SmallLabelDp = 9.5f;

        public const UInt32 TitleColor = 0xFFFFFFFFU;
        public const UInt32 PrimaryColor = 0xFFFFFFFFU;
        public const UInt32 EyebrowColor = 0xFFD2DAE6U;
        public const UInt32 SecondaryColor = 0xFFDCE4F0U;
    }

    /// <summary>
    /// Canonical Font Awesome 7 Free codepoints used consistently throughout LUMOS OS.
    /// </summary>
    public static class Glyphs
    {
        // Navigation & Chrome
        public const Int32 ArrowLeft = 0xF060;
        public const Int32 ArrowRight = 0xF061;
        public const Int32 ArrowUp = 0xF062;
        public const Int32 ArrowDown = 0xF063;
        public const Int32 ChevronUp = 0xF077;
        public const Int32 ChevronDown = 0xF078;
        public const Int32 ChevronRight = 0xF054;
        public const Int32 ChevronLeft = 0xF053;
        public const Int32 Close = 0xF00D;
        public const Int32 Check = 0xF00C;
        public const Int32 Plus = 0xF067;
        public const Int32 Minus = 0xF068;
        public const Int32 Search = 0xF002;
        public const Int32 Ellipsis = 0xF141;
        public const Int32 EllipsisVertical = 0xF142;
        public const Int32 Bars = 0xF0C9;
        public const Int32 Refresh = 0xF021;
        public const Int32 Trash = 0xF1F8;
        public const Int32 DeleteLeft = 0xF55A;
        public const Int32 Keyboard = 0xF11C;
        public const Int32 Info = 0xF05A;
        public const Int32 Warning = 0xF071;
        public const Int32 Thumbtack = 0xF08D;
        public const Int32 FaceSmile = 0xF118;
        public const Int32 Calendar = 0xF073;
        public const Int32 Compress = 0xF066;
        public const Int32 GripVertical = 0xF58E;
        public const Int32 ResizeArrows = 0xF424;

        // Hardware, Power & Settings
        public const Int32 Wifi = 0xF1EB;
        public const Int32 VolumeHigh = 0xF028;
        public const Int32 Headphones = 0xF025;
        public const Int32 Sun = 0xF185;
        public const Int32 Moon = 0xF186;
        public const Int32 Lightbulb = 0xF0EB;
        public const Int32 Palette = 0xF53F;
        public const Int32 Sliders = 0xF1DE;
        public const Int32 BatteryFull = 0xF240;
        public const Int32 Bolt = 0xF0E7;
        public const Int32 Leaf = 0xF06C;
        public const Int32 Lock = 0xF023;
        public const Int32 Unlock = 0xF09C;
        public const Int32 Key = 0xF084;
        public const Int32 Shield = 0xF3ED;
        public const Int32 Globe = 0xF0AC;
        public const Int32 Clock = 0xF017;
        public const Int32 Bell = 0xF0F3;
        public const Int32 Mobile = 0xF3CE;
        public const Int32 Microchip = 0xF2DB;
        public const Int32 Memory = 0xF538;
        public const Int32 HardDrive = 0xF0A0;
        public const Int32 Display = 0xF390;
        public const Int32 PowerOff = 0xF011;
        public const Int32 Gear = 0xF013;
        public const Int32 Eye = 0xF06E;
        public const Int32 EyeSlash = 0xF070;

        // Apps & Media
        public const Int32 Music = 0xF001;
        public const Int32 Play = 0xF04B;
        public const Int32 Pause = 0xF04C;
        public const Int32 Stop = 0xF04D;
        public const Int32 PrevTrack = 0xF048;
        public const Int32 NextTrack = 0xF051;
        public const Int32 Backward = 0xF04A;
        public const Int32 Forward = 0xF04E;
        public const Int32 Repeat = 0xF363;
        public const Int32 Image = 0xF03E;
        public const Int32 Camera = 0xF030;
        public const Int32 Broadcast = 0xF519;
        public const Int32 Star = 0xF005;
        public const Int32 Bookmark = 0xF02E;
        public const Int32 ShoppingBag = 0xF290;
        public const Int32 Download = 0xF019;
        public const Int32 StickyNote = 0xF249;
        public const Int32 Pen = 0xF304;
        public const Int32 Calculator = 0xF1EC;
        public const Int32 Stopwatch = 0xF2F2;
        public const Int32 Hourglass = 0xF252;
        public const Int32 Flag = 0xF024;
        public const Int32 History = 0xF1DA;
        public const Int32 Folder = 0xF07B;
        public const Int32 File = 0xF15B;
        public const Int32 FileLines = 0xF15C;
        public const Int32 House = 0xF015;
        public const Int32 Terminal = 0xF120;
        public const Int32 Compass = 0xF14E;
        public const Int32 Film = 0xF008;
        public const Int32 Paintbrush = 0xF1FC;
        public const Int32 ChartLine = 0xF201;
        public const Int32 Code = 0xF121;
        public const Int32 CloudDownload = 0xF0ED;
        public const Int32 MagnifyingPlus = 0xF00E;
        public const Int32 MagnifyingMinus = 0xF010;
        public const Int32 WindowRestore = 0xF2D2;
        public const Int32 BorderAll = 0xF84C;
        public const Int32 Expand = 0xF065;
        public const Int32 User = 0xF007;
        public const Int32 Phone = 0xF095;
        public const Int32 Envelope = 0xF0E0;
        public const Int32 AddressBook = 0xF2B9;
        public const Int32 Microphone = 0xF130;
        public const Int32 Waveform = 0xF83E;
        public const Int32 Cloud = 0xF0C2;
        public const Int32 CloudSun = 0xF6C4;
        public const Int32 CloudRain = 0xF73D;
        public const Int32 CloudShowersHeavy = 0xF740;
        public const Int32 CloudBolt = 0xF76C;
        public const Int32 Snowflake = 0xF2DC;
        public const Int32 Smog = 0xF75F;
        public const Int32 Wind = 0xF72E;
        public const Int32 Droplet = 0xF043;
        public const Int32 LocationDot = 0xF3C5;
        public const Int32 Map = 0xF279;
        public const Int32 Crosshairs = 0xF05B;
        public const Int32 TemperatureHalf = 0xF2C9;
        public const Int32 ListCheck = 0xF0AE;
        public const Int32 ArrowsLeftRight = 0xF362;
        public const Int32 ArrowsUpDown = 0xF07D;
        public const Int32 Columns = 0xF0DB;
        public const Int32 Copy = 0xF0C5;
        public const Int32 Square = 0xF0C8;
        public const Int32 SquareCheck = 0xF14A;
        public const Int32 Bluetooth = 0xF293;
        public const Int32 BluetoothB = 0xF294;
        public const Int32 Usb = 0xF287;
        public const Int32 Newspaper = 0xF1EA;
        public const Int32 BookOpen = 0xF518;
        public const Int32 Comment = 0xF075;
        public const Int32 Comments = 0xF086;
        public const Int32 PaperPlane = 0xF1D8;
        public const Int32 Video = 0xF03D;
        public const Int32 Reply = 0xF3E5;
        public const Int32 Inbox = 0xF01C;
        public const Int32 Paperclip = 0xF0C6;
        public const Int32 TableCells = 0xF00A;
        public const Int32 UserPlus = 0xF234;
    }
}
