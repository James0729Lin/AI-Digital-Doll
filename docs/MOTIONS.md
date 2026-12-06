# Baked motions (HS2)

When `user://characters/motions` (on Windows `%APPDATA%\AIDigitalDoll\characters\motions`)
holds a `motions.json` index and its `.hsm` files, the doll stands with a motion-captured
idle loop instead of the procedural one, now and then plays a short action (thinking, a
yawn, a giggle), and shows strong feelings with emotion loops. Walking, being carried,
falling, gestures and getting changed stay procedural; the motion layer fades out for them
and back in afterwards.

The files are baked from HoneySelect 2 Studio by the HS2VrmExport BepInEx plugin
(`motions=<dir>` in its job file). They are the game's assets: for personal use only, never
committed or shipped with the app.

## Format (.hsm, gzip)

`"HSM1"`, fps (float), frames (int), loop (bool), bone count (int), bone names (Godot
humanoid names, or the model's own bone names for helper bones), then per frame one int16
quaternion (x, y, z, w × 32767) per bone and the hips offset (3 floats, metres for a
1.55 m character).

Each rotation W is the bone's turn against its parent's posed frame, measured from the
rest pose and written in the character frame (x left, y up, z forward). The posed global
rotation of a bone is (W of its ancestors … W) · rest, so the motion plays on any import of
the model whatever its bone axes (`HumanoidRig.MixMotion`).

## Trying one

`--snapshot out.png --motion <id> --time 2` renders a motion by its id in `motions.json`.
Poses can also name a motion: `StrikePose("hs:<id>")`.

## Right-click menu

"HS2 motions" lists every installed motion by kind (reactions, actions, emotions, poses,
on the floor, lying, chair…). Picking one holds it as a pose: a loop for 30 seconds, a
one-shot once; sitting and lying ones get up afterwards. "Stop" returns to the idle loop.
The wardrobe sits next to it.
