# The Box2D/Box3D adapters (a GDExtension built with CMake and linked into the engine) exist on the desktop platforms only.
ADAPTER_PLATFORMS = ("macos", "linuxbsd", "windows")


def has_adapter(env):
    return (
        not env["disable_3d"]
        and not env["disable_physics_2d"]
        and not env["disable_physics_3d"]
        and env["platform"] in ADAPTER_PLATFORMS
    )


def can_build(env, platform):
    # The module is built everywhere: its Box2DWorldSettings, Box3DWorldSettings, Box2DBodySleepSettings,
    # Box3DBodySleepSettings and BoxPhysicsCollisionFilter classes are part of the C# API and its API hash, which must
    # not differ between platforms. Only the adapters are desktop-only (see has_adapter).
    return True


def configure(env):
    # Read by SCsub and by the physics check of SConstruct.
    env["iron_physics_adapter"] = has_adapter(env)
    if has_adapter(env) and env["precision"] != "single":
        raise RuntimeError(
            "The built-in Iron Box adapters require precision=single. "
            "Box2D and Box3D are the only supported physics providers."
        )
