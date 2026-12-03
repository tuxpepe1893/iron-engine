def can_build(env, platform):
    return True


def configure(env):
    pass


def get_doc_classes():
    return [
        "PanoramaServer",
        "PanoramaGameMenu",
        "PanoramaView",
        "PanoramaPanel",
    ]


def get_doc_path():
    return "doc_classes"


def get_icons_path():
    return "icons"
