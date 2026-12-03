def can_build(env, platform):
    # The CLI drives editor-only machinery (export, import, class reference), so it ships in editor builds only.
    return env.editor_build


def configure(env):
    pass
