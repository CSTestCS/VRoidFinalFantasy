# VRoid Final Fantasy

Play the Steam version of **FINAL FANTASY** (the Pixel Remaster of the first game) as your own VRoid avatars, with Mixamo animations.

![The sample avatar drawn by the mod: standing, walking, battle stance, attacking, victory and KO](docs/preview.png)

**[Download the mod](dist/VRoidFinalFantasy.zip)** - already have it? Use the [small update](dist/VRoidFinalFantasy-Update.zip), which keeps your avatars and settings.

1. In Steam, right-click FINAL FANTASY > Manage > Browse local files.
2. Drag everything inside the zip into that folder, next to `FINAL FANTASY.exe`.
3. Start the game. The first start takes a few minutes and needs the internet.

Put each `.vrm` avatar in its class folder inside `VRoidAvatars`, and Mixamo `.fbx` files in `VRoidAvatars/Animations`.
`VRoidAvatars/READ ME FIRST.txt` has the details, settings and uninstall steps.

## Picture detail

Press F7 for more and F6 for less, from 0% (blocky) to 100% (clear HD, the default).

![A simulation of 0% on the left and 100% on the right](docs/fidelity.png)

The game draws battles into a 384 x 216 picture and stretches it, so Fidelity enlarges that picture as well as the avatars.

## Status

Avatar loading (VRM 0.x and 1.0), Mixamo retargeting, drawing and pose selection are tested outside the game.
A player has confirmed that 1.0 works in the game.
Players' logs confirm map avatars, facing and picture enlarging.
**Not yet confirmed in the game:** battle avatars, which 1.3 finds in a new way. `Log/battle.txt` and `Log/game classes.txt` record what the battle is made of. Class codes (`bc_ff1_p001`-`p012` in battle,
`mo_ff1_p001`-`p012` on maps) come from published mods; the order of the classes and the names of battle poses are assumptions.
`Log/sprites seen.txt` shows what the game really uses and `Sprite names.txt` can correct it without a new build.

Known limits: avatars are drawn as animated 2D pictures; hair and clothes don't swing; the game's weapon pictures stay where
the original character held them; two party members of the same class share an avatar.

## For developers

`src/Core` loads VRM and FBX files and draws frames without Unity, `src/Plugin` is the BepInEx 6 IL2CPP plugin,
`src/Tests` runs the checks and draws contact sheets, and `build.sh` makes the zip.
Third-party licences are in `package/THIRD-PARTY.txt`.
