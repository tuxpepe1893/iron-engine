def can_build(env, platform):
    return True


def configure(env):
    env.module_add_dependencies("soundsmith", ["mp3"])


def get_doc_path():
    return "doc_classes"


def get_doc_classes():
    return ["SoundSmith"]
