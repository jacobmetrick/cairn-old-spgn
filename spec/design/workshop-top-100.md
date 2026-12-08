# The Workshop's 100 most-subscribed mods under E13 as built

Companion to [`workshop-top-25.md`](workshop-top-25.md). It asks how each mod would replay with E13 **as built today**
(Cairn Recorder 0.5.2, Cairn Playback 0.9.48): parts A (builds), B (mod-owned save state, at room entries and after
every save), C (config a mod declares in its manifest; none declares yet) and E (picks on a mod's own screen that waits
on a `TaskCompletionSource`). Read 2026-12-05 from the Workshop sorted by total unique subscribers.

Classifications are from the Workshop text unless marked otherwise: **[desc]** is the author's description only,
**[source]** or **[given]** comes from code read or runs played earlier (`workshop-top-25.md`,
`cairn-playback/docs/UNSUPPORTED-MODS.md`). Nothing new was tested for this note.

## How each category should do

| Category | Mods | Expected under E13 as built |
|---|---|---|
| **N**, no run effect (libraries, skins, art, UI, save/reload tools) | 75 | Replays. Nothing to record. |
| **S**, content with its state in the save, or none | 8 | Replays: part B restores saved properties **[inferred]**; lamali's Watcher **[source]**. |
| **C**, gameplay setting read from config | 7 | Replays only with the player's own settings matching, until the mod declares them (part C). Downfall needs one manifest line **[source]**. |
| **P**, own pick screens | 5 | Picks recorded by part E if the screen waits on a task. ARAM: Mayhem is built and tested headless, but a faithful replay with rerolls is not yet seen. The rest are unknown: no source read. |
| **I**, own input outside a screen, or unseeded randomness | 4 | Does not replay where that input or randomness is used. |
| **U**, unknown | 1 | Boninall's Watcher: no public source. |

**Short answer [inferred]:** 83 of 100 should replay with no work (N and S), 7 need their settings declared or matched,
5 depend on part E working for their screens, and 4 do not replay when their own input is used.

## Points to check first

- **Rollback tools.** Rewind (#58) and QuickLink (#84) are counted N because reloads are resumes, but neither says
  whether a rollback reloads a save. If one restores state in memory, a tape keeps inputs that were undone.
- **MpLib (#100)** changes how the game's co-op synchronizers apply snapshots, which is the path Cairn records through.
  Co-op replays with it need one test.
- **KitLib (#77)** is I only through its bundled dev tools (cheats, card and enemy edits); unused, it is N. Its page links
  a separate replay project, `github.com/boardengineer/RunReplays`.
- **Ancient Affection (#54)** keeps its state in the profile, not the run, and that state changes event options.
- **Acheron (#65) and Kafka (#81)** have gacha systems: whether their randomness is seeded is unknown.
- Ultimate Custom Run is not in the top 100.

## By page language (a stand-in for region)

Steam publishes no subscriber counts by country, so a US or China top 100 cannot be built. As a stand-in, each mod's
own Workshop title and description (as the API returns them, BBCode and links removed) were sorted by script into
**Chinese only** (Chinese characters and under 5 English words), **both** (15 or more Chinese characters and 5 or more
English words) or **English** (the rest). This shows who each page was written for, not where its subscribers are
**[inferred]**: Chinese players also use English-only mods, and the reverse. It cannot tell the US from other
English-speaking regions. ARAM: Mayhem and its expansion count as English: their pages are English apart from the
Chinese name.

| Page language | Mods | In the top 50 | Lifetime subscribers (sum) | Categories |
|---|---|---|---|---|
| English | 55 | 28 | 10,994,285 | N 37, S 6, C 5, P 4, I 3 |
| Chinese and English | 37 | 19 | 5,093,313 | N 30, S 2, C 2, P 1, I 1, U 1 |
| Chinese only | 8 | 3 | 989,271 | N 8 |

So Chinese-language pages (45 of 100) are mostly skins, card art, animations and UI tools. Of the mods that change a
run, English pages hold 18 and bilingual pages 7 (Boninall's Watcher, Gojo, YuWanCard, Pengo's Tarot, Free Loadout,
WineFox, Ryoshu). No Chinese-only page in the top 100 changes a run.

- **Chinese only:** 14 LierenTV Spire mod; 18 Orchis Necrobinder Skin; 48 Silent card art rework; 61 Pig Defect skin; 80 Nailong laugh; 91 Better Menu quick SL; 93 unlock_all; 96 LowHp Play RainieLove.
- **Chinese and English:** 9 Merchant2CuteII; 12 ModConfig (PiPi); 13 Watcher (boninall); 15 anaer necrobinderSkin; 19 neowSkin; 20 Card art: Regent; 22 More Ironclad Animations; 26 More Defect Animations; 27 Card art: Necrobinder; 31 More Necrobinder Animations; 33 Skada (PiPi); 36 RTRsMoeifyMod Ancients; 37 RTRsMoeifyMod Monsters; 38 More Silent Animations; 40 MinionLib; 44 Regent Cards Anime Rework; 46 Ironclad card art (NSFW); 47 SpeedX (PiPi); 50 DanmakuSpire; 52 Card art: Ironclad; 56 KaguyaRegentMSGKSkin; 58 Rewind (PiPi); 60 Free Loadout; 62 Claude the Saintess; 63 Ancients feminized (NSFW); 67 YuWanCard; 68 WineFox; 71 MintModSkin2; 74 Gojo Satoru; 75 CznStyleUI; 78 CZN Sereniel; 79 Pengo's Tarot Enchantments; 84 QuickLink (PiPi); 86 Alice Defect Visual Pack; 90 Ryoshu (Limbus); 95 Merchant sisters; 99 Hatsune Miku Fool skin.
- **English:** the other 55.
## Extra test mods outside the top 100

Chosen by the user on 2026-12-05 for variety in act structure; copies are kept in `sts2-envs\mod-builds\workshop`.

| Mod | Workshop ID | Category | Why |
|---|---|---|---|
| Acts from the Past 1.0.12 | 3839934327 | S [desc] | Slay the Spire 1's three acts as alternate acts; content only, by its description. Act generation and its RNG are the thing to test. |
| Act Toggler 2 1.0.0 | 3787796638 | C [desc] | Chooses which acts can appear "with a config". The config is the mod's own file, not declared config or run save. Played tape D666EULNXUTP (Recorder 0.5.4, 2026-12-06) replays only when the replaying game has the same settings: with other settings the acts are drawn differently and the replay diverges at the run start. From Recorder 0.5.5 the tape carries the run's acts (Cairn E19, run params key 10) and Playback 0.9.85 uses them: a copy of that tape with the key added replays clean with other settings (headless, sts2-envs `acts-from-tape`). Played tape F575183ZBYHX (Recorder 0.5.8, 2026-12-07) carries its acts and replays clean 75/75 (Playback 0.9.96) with no Act Toggler 2 settings file. |

## The list

Subscribers: lifetime / current, as the Workshop API reported them. The sort follows lifetime subscribers. The Workshop
listed 6,373 ready-to-use items; no collections were in the top 100.

| # | Mod | Workshop ID | Subscribers | What it is | Category | Why |
|---|---|---|---|---|---|---|
| 1 | BaseLib | 3737335127 | 1,332,446 / 1,112,045 | Modding library | N [given] | library; given. Source: https://github.com/Alchyr/BaseLib-StS2 |
| 2 | RitsuLib | 3747602295 | 1,083,638 / 914,217 | Modding framework and QoL tooling | N [given] | library; given. |
| 3 | ARAM: Mayhem | 3747501308 | 661,048 / 478,890 | Hextech rune modifier system | P [given] | rune screens use a task; rerolls change saved state; given. Source: https://github.com/s1f102500012/HextechRunes |
| 4 | Quick Restart 2 | 3737322022 | 467,081 / 328,368 | Reload room from last save | N [given] | restart tool; given. |
| 5 | MSGK_Regent | 3748603697 | 450,390 / 329,362 | Regent skin | N [desc] | skin. |
| 6 | Regent FX Omnistar | 3747497501 | 419,162 / 316,008 | Regent visual effects | N [desc] | visual effects only. Source: https://github.com/vitechliu/sts2_regent_fx |
| 7 | JmcModLib | 3747526103 | 413,771 / 330,299 | Modding library | N [given] | library; given. Source: https://github.com/JMC-Mods/SlayTheSpire2_JmcModLib, https://github.com/JMC2002/JmcModLib |
| 8 | ARAM: Mayhem: Extra Expansion Pack | 3749708876 | 366,877 / 261,207 | More runes/enchantments for ARAM | P [given] | adds to ARAM rune screens; given. Source: https://github.com/s1f102500012/HextechRunes |
| 9 | Merchant2CuteII | 3748331824 | 364,987 / 281,529 | Merchant skin and voice | N [desc] | skin. |
| 10 | Crimson Blade Valkyrie | 3747952763 | 354,031 / 223,173 | Ironclad skin and card art | N [desc] | skin/art. |
| 11 | Minty Spire 2 | 3737336234 | 351,931 / 274,357 | QoL tweaks | N [given] | UI; given. Source: https://github.com/erasels/Minty-Spire-2 |
| 12 | ModConfig (PiPi) | 3747557003 | 340,418 / 254,050 | Mod config framework | N [given] | library; given. Source: https://github.com/xhyrzldf/ModConfig-STS2 |
| 13 | Watcher (boninall) | 3747526116 | 307,935 / 181,699 | Watcher character (CN) | U [given] | no source; given (Prophet form is a separate mod). |
| 14 | LierenTV Spire mod | 3787753911 | 305,689 / 245,047 | Silent reskin | N [desc] | skin (tags Art/reskin). |
| 15 | anaer necrobinderSkin | 3747597614 | 285,171 / 163,517 | Necrobinder skin | N [desc] | skin. |
| 16 | anaer regentSkin | 3747589574 | 256,766 / 145,593 | Regent skin | N [desc] | skin. |
| 17 | Quick SL | 3747539544 | 246,945 / 203,075 | Quick save/load | N [given] | save/reload tool; given. Source: https://github.com/JMC-Mods/SlayTheSpire2_QuickSL |
| 18 | Orchis Necrobinder Skin | 3749627968 | 220,048 / 140,868 | Necrobinder skin | N [desc] | skin. |
| 19 | neowSkin | 3747611326 | 216,908 / 140,016 | Neow skin | N [desc] | skin. |
| 20 | Card art: Regent | 3747751411 | 214,774 / 146,389 | Regent card art | N [desc] | art. |
| 21 | The Watcher (lamali) | 3747492505 | 200,939 / 76,379 | Watcher character port | S [source] | given [source]. Source: https://github.com/lamali292/WatcherMod |
| 22 | More Ironclad Animations | 3798368044 | 196,061 / 151,925 | Extra Ironclad animations | N [desc] | visual only. |
| 23 | Intent Graph | 3747528152 | 194,505 / 146,734 | Enemy intents as state graph | N [desc] | info display. Source: https://github.com/chaofan-stsmods/intentgraph2 |
| 24 | Auto-Anthonyology | 3786611028 | 191,653 / 118,731 | Randomly generated cards per run | I [source] | Card Tinkering takes input without a task; given [source]. |
| 25 | Downfall - Classic | 3747508091 | 184,131 / 96,907 | Downfall characters port | C [source] | PrismaticOption setting; own screens sync via game; given [source]. Source: https://github.com/lamali292/Downfall |
| 26 | More Defect Animations | 3810696310 | 182,541 / 143,244 | Extra Defect card effects | N [desc] | visual only. |
| 27 | Card art: Necrobinder | 3747767062 | 178,527 / 120,405 | Necrobinder card art | N [desc] | art. |
| 28 | AutoModSubscriber | 3750485606 | 178,515 / 118,396 | Align mod list with co-op host | N [desc] | mod management. Source: https://github.com/Jianbao233/AutoModSubscriber |
| 29 | AncientWaifus | 3748235030 | 169,088 / 110,396 | Ancient art/L2D, card and relic art | N [desc] | art only despite tags. |
| 30 | Better Mod Menu | 3748029698 | 165,801 / 104,109 | Mod menu profiles/load order | N [desc] | mod management UI. Source: https://github.com/Hellfrosted/BetterModMenu |
| 31 | More Necrobinder Animations | 3816316338 | 164,259 / 130,878 | Extra Necrobinder card effects | N [desc] | visual only. |
| 32 | Load Order Manager | 3747605109 | 157,557 / 103,541 | Mod load-order UI | N [desc] | mod management UI. Source: https://github.com/Jianbao233/STS2-LoadOrderManager |
| 33 | Skada (PiPi) | 3747557283 | 156,552 / 117,263 | Combat damage meter | N [desc] | info display. |
| 34 | Skin Changer | 3787302680 | 156,029 / 107,922 | Skin switcher | N [desc] | cosmetic. Source: https://github.com/WhiteCatKing/STS2-SkinChanger-dev |
| 35 | Nightveil Nekoninja | 3759576970 | 153,943 / 94,527 | Silent skin and card art | N [desc] | skin/art. |
| 36 | RTRsMoeifyMod Ancients | 3748079655 | 150,641 / 90,562 | Ancients reskin | N [desc] | skin. |
| 37 | RTRsMoeifyMod Monsters | 3748256973 | 148,178 / 85,904 | Monster reskin | N [desc] | skin. |
| 38 | More Silent Animations | 3821353824 | 146,312 / 114,180 | Silent animations, Bullet Time combo planner | N [desc] | visual; Bullet Time queues normal card plays. |
| 39 | Multiplayer Limit Break | 3747606832 | 141,672 / 111,640 | Co-op up to 16 players, player scaling | C [desc] | host-tuned difficulty scaling setting; >4-player co-op also untested. Source: https://github.com/BAKAOLC/STS2-MultiplayerLimitBreak |
| 40 | MinionLib | 3747595039 | 139,928 / 82,783 | Library for minions/component cards | N [desc] | library. Source: https://github.com/FuYnAloft/MinionLib |
| 41 | LexNinja2 | 3747530622 | 132,587 / 74,820 | LexNinja character | C [desc] | 'Challenge Mode' config toggle; also opt-out telemetry upload. Source: https://github.com/Flimsyyy/LexNinja2 |
| 42 | Mod Config | 3749062616 | 131,507 / 94,830 | Mod config framework | N [desc] | library. |
| 43 | SignatureLib | 3748986432 | 129,769 / 79,134 | Alt card art library | N [desc] | cosmetic library. Source: https://github.com/Hanatoke/SignatureLib |
| 44 | Regent Cards Anime Rework | 3747626664 | 126,436 / 84,160 | Regent card art | N [desc] | art. |
| 45 | Import Vanilla Saves | 3747503308 | 126,020 / 89,512 | Copy vanilla saves into modded profile | N [desc] | profile tool. Source: https://github.com/Ind-E/ImportVanillaSaves |
| 46 | Ironclad card art (NSFW) | 3773072493 | 122,824 / 50,256 | Card art | N [desc] | art. |
| 47 | SpeedX (PiPi) | 3747557357 | 122,405 / 97,461 | Game speed-up and auto end turn/loot | N [desc] | speed; automation uses normal actions. |
| 48 | Silent card art rework | 3747583717 | 117,672 / 61,246 | Silent card art | N [desc] | art. |
| 49 | Better Save Slots | 3747533700 | 116,643 / 83,346 | Fix missing modded saves | N [desc] | save tool. Source: https://github.com/JMC-Mods/SlayTheSpire2_BetterSaveSlots |
| 50 | DanmakuSpire | 3779807977 | 115,822 / 75,959 | Scrolling comment overlay | N [desc] | display only, no content. |
| 51 | Random Foreseer | 3747531952 | 114,957 / 101,399 | Predicts RNG outcomes | N [desc] | info display. |
| 52 | Card art: Ironclad | 3779055290 | 113,723 / 79,227 | Ironclad card art | N [desc] | art. |
| 53 | Show Player Hand Cards | 3747606660 | 109,486 / 77,719 | Show teammates' hands | N [desc] | info display. Source: https://github.com/BAKAOLC/sts-2-show-player-hand-cards |
| 54 | Ancient Affection | 3750930021 | 103,868 / 50,441 | Ancient affection, story, Vakuu fight | C [desc] | profile-persistent affection changes run choices, not in run save. |
| 55 | Who Carried? 2.0 | 3802205096 | 101,607 / 84,361 | Co-op stats and run history | N [desc] | info display. Source: https://github.com/huntlol-dev/Who-Carried |
| 56 | KaguyaRegentMSGKSkin | 3747762234 | 100,987 / 55,258 | Regent skin | N [desc] | skin. |
| 57 | LustTravel2 | 3780369635 | 99,397 / 47,447 | 2 NSFW characters, 160+ cards | S [desc] | character content; epoch unlocks. |
| 58 | Rewind (PiPi) | 3747557762 | 98,321 / 74,295 | Turn and map-checkpoint rewind | N [desc] | undo tool; unverified whether rewind goes through a save reload. |
| 59 | Booba Necrobinder Mod | 3748931996 | 96,716 / 48,372 | Necrobinder visuals | N [desc] | skin. |
| 60 | Free Loadout | 3747573916 | 92,752 / 58,779 | Console to edit cards/relics/enemies mid-run | I [desc] | cheat panel changes the run outside choices. |
| 61 | Pig Defect skin | 3748645069 | 92,750 / 44,755 | Defect skin | N [desc] | skin. |
| 62 | Claude the Saintess | 3841341540 | 91,889 / 78,712 | Fool skin | N [desc] | skin. |
| 63 | Ancients feminized (NSFW) | 3788855255 | 91,287 / 48,229 | Ancient art | N [desc] | art. |
| 64 | Mesugaki Regent Skin Fix | 3783173082 | 80,210 / 58,419 | Fix for MSGK_Regent | N [desc] | skin patch. |
| 65 | Acheron (HSR) | 3747588205 | 79,872 / 37,560 | Acheron character, Eidolon gacha | P [desc] | gacha upgrade system likely own screen; RNG source unknown. |
| 66 | Draw & Guess | 3769077257 | 78,493 / 35,340 | Draw a card, AI guesses it | I [desc] | free drawing input decides the card; Neow settings screen. Source: https://github.com/QingTian-222/Sts2Mod_DrawAndGuessMod |
| 67 | YuWanCard | 3747566068 | 78,155 / 34,473 | Pig character, colorless cards, Malice/Balatro/Endless modes | C [desc] | Malice level and modes chosen as settings; random enemy affixes. Source: https://github.com/YuWan886/Sts2-YuWanCard |
| 68 | WineFox | 3747599967 | 77,399 / 38,620 | WineFox character, crafting | S [desc] | character content. Source: https://github.com/LuoTianOrange/STS2_WineFox |
| 69 | STS2 Mod Translator | 3752522987 | 76,881 / 44,290 | Translate other mods' text | N [desc] | localization. Source: https://github.com/ing-gom/sts2-mod-translator |
| 70 | Endless Mode | 3747729740 | 74,133 / 40,306 | Loop back to Act 1 after Architect | C [desc] | bonus % and relic toggles in config panel. |
| 71 | MintModSkin2 | 3747527467 | 73,238 / 22,527 | Character skins (NSFW) | N [desc] | skin. |
| 72 | Maya Ironclad skin | 3782484322 | 73,208 / 43,658 | Ironclad skin | N [desc] | skin. |
| 73 | Unlock the Spire | 3748608067 | 72,003 / 51,177 | Unlock all content in profile | N [desc] | profile unlocks (recorded as player unlocks). |
| 74 | Gojo Satoru | 3804825446 | 71,891 / 38,974 | Gojo character, Act 4 Shinjuku | C [desc] | Act 4 can be turned off in RitsuLib settings. |
| 75 | CznStyleUI | 3771060891 | 71,248 / 30,122 | CZN-style UI | N [desc] | presentation only (stated). |
| 76 | Hornet | 3747589529 | 69,907 / 29,942 | Hornet character | S [desc] | character content. |
| 77 | KitLib | 3747619669 | 69,816 / 36,974 | Library, mod panel, dev tools/cheats | I [desc] | bundled Dev Tools edit cards/enemy state mid-run. Source: https://github.com/WRXinYue/STS2-KitLib |
| 78 | CZN Sereniel | 3761681399 | 68,578 / 37,219 | Defect skin | N [desc] | skin. |
| 79 | Pengo's Tarot Enchantments | 3747679239 | 68,032 / 26,924 | Tarot/planet enchantments via shop draws | P [desc] | own tarot draw/enchant flow at shop and rest sites. |
| 80 | Nailong laugh | 3754231537 | 67,636 / 43,690 | Hotkey laugh animation | N [desc] | cosmetic. Source: https://github.com/Schurfroggy/sts2-nndx |
| 81 | Kafka (HSR) | 3747588119 | 66,066 / 32,178 | Kafka character, Eidolon gacha, Rewrite | P [desc] | gacha and Rewrite card tweaking likely own screens. |
| 82 | Quick SL Button | 3751898896 | 65,943 / 44,215 | Quick reload button | N [desc] | reload tool. |
| 83 | Skin Manager And Skin Panel | 3747586566 | 65,896 / 27,800 | Skin prerequisite | N [desc] | cosmetic. |
| 84 | QuickLink (PiPi) | 3747557834 | 65,774 / 47,168 | Co-op combat reset/map rollback | N [desc] | rollback tool; mechanism unverified. |
| 85 | Voice Framework | 3780124701 | 65,728 / 40,412 | Character voice playback | N [desc] | audio. |
| 86 | Alice Defect Visual Pack | 3748583469 | 64,622 / 30,827 | Defect skin and voice | N [desc] | skin. |
| 87 | Ancients Awakened | 3747492675 | 64,409 / 33,795 | New Ancients | S [desc] | event content; configs moved to a separate mod. Source: https://github.com/BubbleTanks/AncientsAwakened |
| 88 | Orlea Necrobinder Skin | 3747788291 | 63,365 / 28,727 | Necrobinder skin | N [desc] | skin. |
| 89 | Succubus Mod | 3747626678 | 62,907 / 21,133 | Character (no description) | S [desc] | character tag only; weak basis. |
| 90 | Ryoshu (Limbus) | 3747528329 | 62,847 / 24,040 | Ryoshu character | S [desc] | character content. |
| 91 | Better Menu quick SL | 3747626826 | 62,483 / 49,297 | Quick save/load, restart | N [desc] | reload tool. |
| 92 | STS2 Skin Manager | 3747513223 | 62,261 / 25,503 | Skin manager | N [desc] | cosmetic. Source: https://github.com/ing-gom/Sts2SkinManager |
| 93 | unlock_all | 3766881294 | 61,960 / 48,366 | Auto unlock all on start | N [desc] | profile unlocks. |
| 94 | Marisa | 3747647777 | 61,744 / 25,989 | Marisa character | S [desc] | character content. Source: https://github.com/lf201014/STS2_MarisaMod |
| 95 | Merchant sisters | 3802714533 | 61,659 / 39,823 | Merchant reskin | N [desc] | skin. |
| 96 | LowHp Play RainieLove | 3784258606 | 61,033 / 41,765 | Low-HP music | N [desc] | audio. |
| 97 | Multiplayer Mod Sync | 3762348066 | 60,535 / 37,254 | Match client mods to host | N [desc] | mod management. |
| 98 | BossSkin | 3795439955 | 60,334 / 40,054 | Boss skins | N [desc] | skin. |
| 99 | Hatsune Miku Fool skin | 3841981500 | 60,232 / 40,396 | Fool skin | N [desc] | skin. Source: https://github.com/hcxmmx/sts2-miku-skin |
| 100 | MpLib | 3792205243 | 60,098 / 35,898 | Co-op sync patch layer | N [desc] | no content; patches game synchronizers (co-op replay worth a test). |

