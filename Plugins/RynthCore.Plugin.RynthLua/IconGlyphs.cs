namespace RynthCore.Plugin.RynthLua;

/// <summary>
/// views.Icons (op level 3 scope, 2026-11-25; works on any engine): the Phosphor glyphs the RynthCore
/// engine merges into every UI font, by name. Generated from RynthCore's ImGui/PhosphorIcons.cs, only
/// the names in PhosphorIcons.Baked (a glyph outside the atlas draws as nothing): an unknown name is nil.
/// The engine bakes 121 icons; regenerate this table when it bakes more.
/// </summary>
internal static class IconGlyphs
{
    public static readonly (string Name, string Glyph)[] All =
    {
        ("AppWindow", "\uE5DA"), ("ArrowCircleUp", "\uE030"), ("ArrowCounterClockwise", "\uE038"),
        ("ArrowDown", "\uE03E"), ("ArrowFatDown", "\uE518"), ("ArrowFatLinesDown", "\uE524"),
        ("ArrowLeft", "\uE058"), ("ArrowRight", "\uE06C"), ("ArrowSquareIn", "\uE5DC"), ("ArrowSquareOut", "\uE5DE"),
        ("ArrowUp", "\uE08E"), ("ArrowsClockwise", "\uE094"), ("ArrowsInLineVertical", "\uE532"),
        ("ArrowsOutLineVertical", "\uE536"), ("Backpack", "\uE922"), ("Bag", "\uE0B0"), ("Barbell", "\uE0B6"),
        ("BatteryCharging", "\uE0BA"), ("Binoculars", "\uEA64"), ("Brain", "\uE74E"), ("CaretDown", "\uE136"),
        ("CaretLeft", "\uE138"), ("CaretRight", "\uE13A"), ("CaretUp", "\uE13C"), ("CastleTurret", "\uE9D0"),
        ("ChartBar", "\uE150"), ("ChartLineUp", "\uE156"), ("ChatCircleText", "\uE16E"), ("Check", "\uE182"),
        ("CheckSquare", "\uE186"), ("ClipboardText", "\uE198"), ("ClockCounterClockwise", "\uE1A0"),
        ("Code", "\uE1BC"), ("Coins", "\uE78E"), ("Compass", "\uE1C8"), ("Copy", "\uE1CA"), ("Crosshair", "\uE1D6"),
        ("Crown", "\uE614"), ("DotsSixVertical", "\uEAE2"), ("DotsThree", "\uE1FE"), ("Drop", "\uE210"),
        ("Eraser", "\uE21E"), ("Eye", "\uE220"), ("FileCode", "\uE914"), ("FilePlus", "\uE236"), ("Files", "\uE710"),
        ("Fire", "\uE242"), ("Flask", "\uE79E"), ("FloppyDisk", "\uE248"), ("Footprints", "\uEA88"),
        ("Funnel", "\uE266"), ("Gear", "\uE270"), ("Gift", "\uE276"), ("GlobeHemisphereWest", "\uE28C"),
        ("GraduationCap", "\uE62C"), ("Hammer", "\uE80E"), ("Heart", "\uE2A8"), ("HeartBreak", "\uEBE8"),
        ("Heartbeat", "\uE2AC"), ("Hourglass", "\uE2B2"), ("HourglassMedium", "\uE2B8"), ("Info", "\uE2CE"),
        ("Keyboard", "\uE2D8"), ("Knife", "\uE636"), ("Leaf", "\uE2DA"), ("Lightning", "\uE2DE"),
        ("ListChecks", "\uEADC"), ("Lock", "\uE2FA"), ("LockOpen", "\uE306"), ("MagicWand", "\uE6B6"),
        ("MagnifyingGlass", "\uE30C"), ("MapPin", "\uE316"), ("MapPinPlus", "\uE314"), ("MapTrifold", "\uE31A"),
        ("Minus", "\uE32A"), ("Monitor", "\uE32E"), ("Moon", "\uE330"), ("NavigationArrow", "\uEADE"),
        ("Package", "\uE390"), ("Path", "\uE39C"), ("Pause", "\uE39E"), ("PencilSimple", "\uE3B4"),
        ("PersonSimpleRun", "\uE730"), ("Play", "\uE3D0"), ("Plus", "\uE3D4"), ("PushPin", "\uE3E2"),
        ("Resize", "\uED6E"), ("Robot", "\uE762"), ("Ruler", "\uE6B8"), ("Scales", "\uE750"), ("Scissors", "\uEAE0"),
        ("Scroll", "\uEB7A"), ("Shield", "\uE40A"), ("ShieldSlash", "\uE410"), ("ShieldWarning", "\uE412"),
        ("Skull", "\uE916"), ("SlidersHorizontal", "\uE434"), ("SneakerMove", "\uED60"), ("Snowflake", "\uE5AA"),
        ("SortAscending", "\uE444"), ("SortDescending", "\uE446"), ("Sparkle", "\uE6A2"), ("Spiral", "\uE9FA"),
        ("Square", "\uE45E"), ("SquaresFour", "\uE464"), ("Star", "\uE46A"), ("Stop", "\uE46C"),
        ("Storefront", "\uE470"), ("Sun", "\uE472"), ("Sword", "\uE5BA"), ("Target", "\uE47C"),
        ("TerminalWindow", "\uEAE8"), ("TextAa", "\uE6EE"), ("Trash", "\uE4A6"), ("TreasureChest", "\uEDE2"),
        ("TrendDown", "\uE4AC"), ("User", "\uE4C2"), ("UsersThree", "\uE68E"), ("Warning", "\uE4E0"),
        ("Wrench", "\uE5D4"), ("X", "\uE4F6"),
    };
}
