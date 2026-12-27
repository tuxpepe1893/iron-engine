# Peg Drop

Run this local s&box-format sample with Iron on a desktop using Python 3.10+ and the .NET 11 SDK. From the extracted Iron directory, run

```sh
python3 iron_sbox.py examples/peg_drop/pegs.sbproj --strict --run
```

Twenty balls drop through six rows of pegs. The assembly uses text ModelDoc
primitives, instance tints, a camera and three lights. Box3D simulates the
ball impacts. Locking motion along the source X axis keeps the balls on
the board.

To keep an editable preview, use a new output folder.

```sh
python3 iron_sbox.py examples/peg_drop/pegs.sbproj --output "$HOME/PegPreview"
./iron-engine --path "$HOME/PegPreview"
```

Change a ball's `Elasticity` or `Tint` in `Assets/pegs.scene` and relaunch
the generated project. Its `source.json` file points to this folder.

## Orbit benchmark

The optional second scene spawns 216 moving spheres. To time a six-second
camera orbit in a window, run this from the extracted Iron directory.

```sh
python3 iron_sbox.py examples/peg_drop/pegs.sbproj --scene orbit.scene --strict --sample 6 --render-sample
```

Omit `--render-sample` for headless timing. Use `--benchmarks --run` in place
of the two sampling options for a continuous preview.
