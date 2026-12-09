# Fixtures

`tone.ogg` and `tone.mp3` are half a second of a 440 Hz sine wave at 22.05 kHz, mono. They are synthesized from nothing, so
they carry no third-party licence. They were made with

```
ffmpeg -f lavfi -i "sine=frequency=440:duration=0.5:sample_rate=22050" -ac 1 -c:a libvorbis -q:a 0 -map_metadata -1 tone.ogg
ffmpeg -f lavfi -i "sine=frequency=440:duration=0.5:sample_rate=22050" -ac 1 -c:a libmp3lame -b:a 32k -map_metadata -1 -write_xing 0 -id3v2_version 0 tone.mp3
```

Every other fixture (models, DDS and other textures) is written by `misc/iron/mounts_fixtures.py` when the test runs.
