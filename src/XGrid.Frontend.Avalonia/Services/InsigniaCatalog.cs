using System;
using System.Collections.Generic;
using System.Linq;

namespace XGrid.Frontend.Avalonia.Services;

/// <summary>One title on the Insignia supported-games list.</summary>
/// <param name="TitleId">XBE certificate title id.</param>
/// <param name="Name">Catalog display name.</param>
public sealed record InsigniaTitle(uint TitleId, string Name);

/// <summary>
/// Embedded snapshot of the Insignia supported-games list (216 titles at the
/// time of writing). The catalog drives the Live badge; the live list at
/// insignia.live remains authoritative. Matching uses the XBE title id first
/// and a normalized display name second.
/// </summary>
public static class InsigniaCatalog
{
    /// <summary>The Insignia setup and account page.</summary>
    public const string AccountUrl = "https://insignia.live/connect/xbox";

    /// <summary>The embedded supported titles.</summary>
    public static IReadOnlyList<InsigniaTitle> Titles { get; } =
    [
        new(0x55530036u, "187 Ride or Die"),
        new(0x45530018u, "25 to Life"),
        new(0x4D4A0009u, "Advent Rising"),
        new(0x54510101u, "AFL Premiership"),
        new(0x5A440004u, "Alien Hominid"),
        new(0x55530043u, "America's Army: Rise of a Soldier"),
        new(0x4D530041u, "Amped 2"),
        new(0x4D570005u, "Area 51"),
        new(0x54540014u, "Army Men - Sarge's War"),
        new(0x49470079u, "Atari Anthology"),
        new(0x4343000Eu, "Auto Modellista"),
        new(0x41560040u, "Bicycle Casino"),
        new(0x55530057u, "Blazing Angels: Squadrons of WWII"),
        new(0x5553005Au, "Brothers in Arms: Earned in Blood"),
        new(0x5553003Cu, "Brothers in Arms: Road to Hill 30"),
        new(0x41430019u, "Burnout 2 - Point of Impact"),
        new(0x4541005Bu, "Burnout 3: Takedown"),
        new(0x4156003Eu, "Cabela's Big Game Hunter 2005 Adventures"),
        new(0x41560019u, "Cabela's Dangerous Hunts"),
        new(0x41560030u, "Cabela's Deer Hunt: 2004 Season"),
        new(0x4156003Fu, "Cabela's Deer Hunt: 2005 Season"),
        new(0x41560051u, "Call of Duty 2: Big Red One"),
        new(0x4156005Du, "Call of Duty 3"),
        new(0x4156002Au, "Call of Duty: Finest Hour"),
        new(0x43430010u, "Capcom Fighting Evolution"),
        new(0x43430008u, "Capcom vs. SNK 2 EO"),
        new(0x54540010u, "Carve"),
        new(0x53430100u, "Championship Manager 2006"),
        new(0x4B420005u, "Chicago Enforcer"),
        new(0x44430004u, "Cold War"),
        new(0x434D0010u, "Colin McRae Rally 04"),
        new(0x434D002Bu, "Colin McRae Rally 2005"),
        new(0x544D0008u, "Conan"),
        new(0x4D530051u, "Conker: Live & Reloaded"),
        new(0x544D000Bu, "Corvette"),
        new(0x48500002u, "Counter Terrorist Special Forces - Fire for Effect"),
        new(0x4D530036u, "Counter-Strike"),
        new(0x4B4E001Cu, "Crime Life - Gang Wars"),
        new(0x4D53006Fu, "Crimson Skies Demo"),
        new(0x4D530021u, "Crimson Skies: High Road to Revenge"),
        new(0x4B4E0021u, "Dance Dance Revolution Ultramix 2 Dancing Stage Unleashed 2"),
        new(0x4B4E0019u, "Dance Dance Revolution: Ultramix"),
        new(0x4B4E001Du, "Dancing Stage Unleashed"),
        new(0x43430016u, "Darkwatch (NTSC)"),
        new(0x5553005Cu, "Darkwatch (PAL)"),
        new(0x54430006u, "Dead or Alive Ultimate"),
        new(0x4E4C0002u, "Delta Force – Black Hawk Down"),
        new(0x41560020u, "Doom 3"),
        new(0x4156004Eu, "DOOM 3: Resurrection of Evil"),
        new(0x42550004u, "Double-S.T.E.A.L - The Second Clash"),
        new(0x49470038u, "DRIV3R"),
        new(0x434D0028u, "England International Football - 2004 Edition"),
        new(0x53450024u, "ESPN College Hoops"),
        new(0x53450028u, "ESPN Major League Baseball"),
        new(0x53450023u, "ESPN NBA Basketball (NTSC)"),
        new(0x5345002Eu, "ESPN NBA Basketball (PAL)"),
        new(0x53450022u, "ESPN NFL Football 2004 (NTSC)"),
        new(0x5345002Cu, "ESPN NFL Football 2004 (PAL)"),
        new(0x53450026u, "ESPN NHL Hockey (NTSC)"),
        new(0x5345002Du, "ESPN NHL Hockey (PAL)"),
        new(0x4D53000Du, "Fable"),
        new(0x4D5300D1u, "Fable: The Lost Chapters"),
        new(0x55530008u, "Far Cry Instincts"),
        new(0x55530060u, "Far Cry Instincts Evolution"),
        new(0x454D0007u, "Ford Racing 2"),
        new(0x4D53006Eu, "Forza Motorsport"),
        new(0x43560007u, "Future Tactics: The Uprising"),
        new(0x4D570022u, "Gauntlet: Seven Sorrows (NTSC)"),
        new(0x4D570033u, "Gauntlet: Seven Sorrows (PAL)"),
        new(0x49470073u, "Godzilla: Save the Earth"),
        new(0x5454007Eu, "Gotcha!"),
        new(0x41560042u, "Greg Hastings' Tournament Paintball"),
        new(0x53410002u, "Guilty Gear X2 #Reload"),
        new(0x53410006u, "Guilty Gear X2 #Reload: The Midnight Carnival"),
        new(0x4156004Bu, "Gun"),
        new(0x5443000Cu, "Gungriffon - Allied Strike (PAL)"),
        new(0x54430009u, "GunGriffon: Allied Strike (USA, Japan)"),
        new(0x4D530064u, "Halo 2"),
        new(0x534300FAu, "Hitman: Blood Money"),
        new(0x434D0024u, "IndyCar Series 2005"),
        new(0x454D001Eu, "Jacked"),
        new(0x545100EFu, "Juiced"),
        new(0x4B4E0025u, "Karaoke Revolution"),
        new(0x4B4E002Eu, "Karaoke Revolution Party"),
        new(0x534E0006u, "King of Fighters 2002"),
        new(0x544D0007u, "Knights of the Temple - Infernal Crusade"),
        new(0x4D570025u, "L.A. Rush"),
        new(0x47560004u, "Land of the Dead: Road to Fiddler's Green"),
        new(0x4541004Du, "Madden NFL 2005"),
        new(0x4156005Cu, "Marvel: Ultimate Alliance"),
        new(0x4D530017u, "MechAssault"),
        new(0x4D53005Bu, "MechAssault (Xbox Live Demo)"),
        new(0x56550019u, "Men of Valor"),
        new(0x56550040u, "Men of Valor (Germany)"),
        new(0x534E0002u, "Metal Slug 3"),
        new(0x58580007u, "Microsoft Windows Media Center Extender for Xbox"),
        new(0x54540079u, "Midnight Club 3: DUB Edition"),
        new(0x54540008u, "Midnight Club II"),
        new(0x4D53002Au, "Midtown Madness 3"),
        new(0x4D57001Cu, "Midway Arcade Treasures"),
        new(0x4D570020u, "Midway Arcade Treasures 2"),
        new(0x4D57002Du, "Midway Arcade Treasures 3"),
        new(0x41560041u, "Monster Garage"),
        new(0x4D570034u, "Mortal Kombat: Armageddon"),
        new(0x4D570019u, "Mortal Kombat: Deception (NTSC) Mortal Kombat: Deception"),
        new(0x4D570023u, "Mortal Kombat: Deception (PAL) Mortal Kombat: Deception"),
        new(0x54540015u, "Motocross Mania 3"),
        new(0x54510016u, "MotoGP 2"),
        new(0x54510088u, "MotoGP 3"),
        new(0x54510015u, "MotoGP: Online Demo"),
        new(0x41560022u, "MTX Mototrax"),
        new(0x56430001u, "Muzzle Flash"),
        new(0x545100EDu, "MX vs. ATV Unleashed"),
        new(0x4356000Eu, "MX World Tour featuring Jamie Little"),
        new(0x5553004Au, "Myst IV Revelation"),
        new(0x45410053u, "NASCAR 2005: Chase for the Cup"),
        new(0x45410051u, "NCAA Football 2005"),
        new(0x4A570002u, "Neighbours from Hell"),
        new(0x4D570026u, "NFL Blitz: The League"),
        new(0x4541004Fu, "NHL 2005 NHL 2005"),
        new(0x54430003u, "Ninja Gaiden"),
        new(0x5443000Du, "Ninja Gaiden BLACK"),
        new(0x55530061u, "Open Season"),
        new(0x434D005Au, "Operation Flashpoint: Elite"),
        new(0x54540017u, "Outlaw Golf 2"),
        new(0x53450036u, "OutRun 2"),
        new(0x53450088u, "OutRun 2006: Coast to Coast"),
        new(0x44430003u, "Painkiller: Hell Wars"),
        new(0x4A570009u, "Panzer Elite Action - Fields of Glory Panzer Elite Action"),
        new(0x4D53004Au, "Phantasy Star Online Episode I & II"),
        new(0x4356000Au, "Pinball Hall of Fame: The Gottlieb Collection"),
        new(0x41480002u, "Playboy: The Mansion"),
        new(0x4253000Bu, "Powerdrome Power Drome"),
        new(0x5553001Du, "Prince of Persia: Sands of Time"),
        new(0x5553003Bu, "Prince of Persia: Warrior Within"),
        new(0x4B4E0030u, "Pro Evolution Soccer 5"),
        new(0x41540003u, "Pro Fishing Challenge"),
        new(0x4D53004Bu, "Project Gotham Racing 2"),
        new(0x53550009u, "Psyvariar 2 - Extend Edition"),
        new(0x41440002u, "Pump It Up: Exceed"),
        new(0x54540011u, "Pure Pinball"),
        new(0x4D530039u, "RalliSport Challenge 2"),
        new(0x4D4A0011u, "Raze's Hell"),
        new(0x584C0001u, "Re-Volt"),
        new(0x5454001Au, "Red Dead Revolver"),
        new(0x41560010u, "Return to Castle Wolfenstein: Tides of War"),
        new(0x53430005u, "Richard Burns Rally"),
        new(0x5454001Bu, "Robotech: Invasion (NTSC)"),
        new(0x5454007Fu, "Robotech: Invasion (PAL)"),
        new(0x4A410006u, "Room Zoom: Race for Impact"),
        new(0x53450021u, "Sega GT Online"),
        new(0x5454000Du, "Serious Sam II"),
        new(0x54540083u, "Shattered Union"),
        new(0x5454008Fu, "Sid Meier's Pirates!"),
        new(0x4D49000Du, "Sniper Elite"),
        new(0x534E0001u, "SNK vs. Capcom: SVC Chaos"),
        new(0x4156001Bu, "Soldier of Fortune II: Double Helix"),
        new(0x53450029u, "Spikeout: Battle Street"),
        new(0x5454007Cu, "Spy Vs. Spy (NTSC)"),
        new(0x54540084u, "Spy Vs. Spy (PAL)"),
        new(0x4C410011u, "Star Wars: Battlefront"),
        new(0x4C41001Au, "Star Wars: Battlefront II"),
        new(0x4C41000Bu, "Star Wars: Jedi Academy"),
        new(0x4C410013u, "Star Wars: Republic Commando"),
        new(0x4C410004u, "Star Wars: The Clone Wars"),
        new(0x43430009u, "Steel Battalion: Line of Contact"),
        new(0x4D49000Bu, "Still Life"),
        new(0x48500001u, "Stolen"),
        new(0x4343000Fu, "Street Fighter Anniversary Collection"),
        new(0x43560008u, "Strike Force Bowling"),
        new(0x56560025u, "SWAT - Global Strike Team"),
        new(0x4343000Du, "Tekki Taisen - Steel Battalion - Line of Contact"),
        new(0x41560026u, "Tenchu: Return From Darkness (NTSC)"),
        new(0x5451001Cu, "Tetris Worlds Online"),
        new(0x56550026u, "The Chronicles of Riddick: Escape from Butcher Bay"),
        new(0x54510018u, "The Punisher"),
        new(0x4D57002Cu, "The Suffering - Ties That Bind"),
        new(0x46530003u, "Thousand Land"),
        new(0x434D000Eu, "TOCA Race Driver"),
        new(0x434D0011u, "TOCA Race Driver 2"),
        new(0x55530006u, "Tom Clancy's Ghost Recon"),
        new(0x55530007u, "Tom Clancy's Ghost Recon: Island Thunder"),
        new(0x55530013u, "Tom Clancy's Rainbow Six 3"),
        new(0x5553005Eu, "Tom Clancy's Splinter Cell Double Agent"),
        new(0x55530019u, "Tom Clancy's Splinter Cell Pandora Tomorrow"),
        new(0x55530038u, "Tom Clancy's Splinter Cell: Chaos Theory"),
        new(0x55530041u, "Tom Clancy's Splinter Cell: Chaos Theory (Versus Mode) Tom Clancy's Splinter Cell: Chaos Theory (VS)"),
        new(0x41560049u, "Tony Hawk’s American Wasteland"),
        new(0x43560009u, "Trigger Man"),
        new(0x4947003Du, "Trivial Pursuit: Unhinged"),
        new(0x42560001u, "Tron 2.0: Killer App"),
        new(0x4D4A000Cu, "Ultra Bust-A-Move"),
        new(0x49470024u, "Unreal Championship"),
        new(0x4D570021u, "Unreal Championship 2 - The Liandri Conflict Unreal Championship 2"),
        new(0x4947003Cu, "Unreal II: The Awakening"),
        new(0x534300F7u, "Urban Chaos: Riot Response"),
        new(0x56550029u, "Van Helsing"),
        new(0x5454000Au, "Vietcong: Purple Haze"),
        new(0x54540016u, "Virtual Pool - Tournament Edition"),
        new(0x4D530027u, "Whacked!"),
        new(0x4D530040u, "Whacked! Trial Version"),
        new(0x434D002Au, "World Championship Snooker 2004"),
        new(0x41560054u, "World Series of Poker"),
        new(0x4D4A0017u, "Worms 4: Mayhem (NTSC)"),
        new(0x434D0052u, "Worms 4: Mayhem (PAL)"),
        new(0x53450035u, "Worms Forts: Under Siege"),
        new(0x54510024u, "WWE WrestleMania 21 (NTSC)"),
        new(0x545100F9u, "WWE WrestleMania 21 (PAL)"),
        new(0x41560047u, "X-Men Legends II: Rise of Apocalypse"),
        new(0x4D5300C8u, "Xbox Live Arcade"),
        new(0x584C000Bu, "Xbox Live Starter Kit Disc / Zunou Taisen Live"),
        new(0x4D53005Au, "Xbox Music Mixer"),
        new(0x4D53007Cu, "Xbox Video Chat"),
        new(0x55530009u, "XIII"),
        new(0x50430001u, "Xyanide"),
        new(0x4A570004u, "Yetisports Arctic Adventures"),
    ];

    private static readonly Dictionary<uint, InsigniaTitle> ByTitleId =
        Titles.ToDictionary(title => title.TitleId);

    private static readonly Dictionary<string, InsigniaTitle> ByName =
        BuildNameIndex();

    /// <summary>Gets the number of titles in the embedded catalog.</summary>
    public static int Count => Titles.Count;

    /// <summary>Finds the catalog entry for a game, preferring its title id.</summary>
    /// <param name="titleId">XBE title id, or 0 when unknown.</param>
    /// <param name="title">Display title used as a fallback.</param>
    /// <returns>The matching entry, or null when the title is not in the catalog.</returns>
    public static InsigniaTitle? Find(uint titleId, string? title)
    {
        if (titleId != 0 && ByTitleId.TryGetValue(titleId, out InsigniaTitle? byId))
        {
            return byId;
        }

        string key = Normalize(title);
        return key.Length > 0 && ByName.TryGetValue(key, out InsigniaTitle? byName)
            ? byName
            : null;
    }

    /// <summary>Returns true when the title is on the embedded Live list.</summary>
    /// <param name="titleId">XBE title id, or 0 when unknown.</param>
    /// <param name="title">Display title fallback.</param>
    /// <returns>True when a known Xbox Live mode exists.</returns>
    public static bool IsSupported(uint titleId, string? title)
    {
        return Find(titleId, title) is not null;
    }

    /// <summary>Normalizes a title for catalog matching.</summary>
    /// <param name="title">Display title or file base name.</param>
    /// <returns>A lowercase alphanumeric key.</returns>
    internal static string Normalize(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        string bare = title;
        int open = bare.IndexOf('(', StringComparison.Ordinal);
        if (open > 0)
        {
            bare = bare[..open];
        }

        open = bare.IndexOf('[', StringComparison.Ordinal);
        if (open > 0)
        {
            bare = bare[..open];
        }

        char[] buffer = new char[bare.Length];
        int length = 0;
        foreach (char character in bare)
        {
            if (char.IsLetterOrDigit(character))
            {
                buffer[length++] = char.ToLowerInvariant(character);
            }
        }

        return new string(buffer, 0, length);
    }

    private static Dictionary<string, InsigniaTitle> BuildNameIndex()
    {
        var index = new Dictionary<string, InsigniaTitle>(StringComparer.Ordinal);
        foreach (InsigniaTitle title in Titles)
        {
            string key = Normalize(title.Name);
            if (key.Length > 0)
            {
                _ = index.TryAdd(key, title);
            }
        }

        return index;
    }
}
