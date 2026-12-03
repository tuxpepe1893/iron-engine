def can_build(env, platform):
    return (
        not env["disable_3d"]
        and not env["disable_physics_2d"]
        and not env["disable_physics_3d"]
        and platform in ("macos", "linuxbsd", "windows")
    )


def configure(env):
    if env["precision"] != "single":
        raise RuntimeError(
            "The built-in Iron Box adapters require precision=single. "
            "Box2D and Box3D are the only supported physics providers."
        )
