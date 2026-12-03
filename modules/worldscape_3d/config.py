def can_build(env, platform):
    return not env["disable_3d"]


def configure(env):
    env.module_add_dependencies("worldscape_3d", ["navigation_3d"])


def get_doc_path():
    return "doc_classes"


def get_doc_classes():
    return [
        "WorldScape3D",
        "WorldScape3DAssetResource",
        "WorldScape3DAssets",
        "WorldScape3DMeshAsset",
        "WorldScape3DTextureAsset",
        "WorldScape3DCollision",
        "WorldScape3DData",
        "WorldScape3DEditor",
        "WorldScape3DInstancer",
        "WorldScape3DMaterial",
        "WorldScape3DRegion",
    ]
