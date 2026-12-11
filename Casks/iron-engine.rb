cask "iron-engine" do
  version "0.2.0"
  sha256 "c80d2255a204bf8cc6758b9f8ba285c0f15802f620d0061cc7eda79170441aa4"

  url "https://github.com/tuxpepe1893/iron-engine/releases/download/v#{version}/iron-engine-macos-arm64.zip"
  name "Iron Engine"
  desc "Agentic-friendly game engine with C# scripting, Borealis 3D, and Panorama UI"
  homepage "https://github.com/tuxpepe1893/iron-engine"

  depends_on arch: :arm64
  depends_on macos: :ventura

  app "Iron Engine.app"
  binary "#{appdir}/Iron Engine.app/Contents/MacOS/iron-engine"
  binary "#{appdir}/Iron Engine.app/Contents/MacOS/iron"

  zap trash: [
    "~/Library/Application Support/Iron Engine",
    "~/Library/Caches/Iron Engine",
    "~/Library/Preferences/org.ironengine.editor.plist",
    "~/Library/Saved Application State/org.ironengine.editor.savedState",
  ]

  caveats <<~EOS
    Iron Engine for macOS is currently distributed as an ad-hoc signed (unsigned) build.
    If macOS Gatekeeper blocks the app on first launch, run:
      xattr -dr com.apple.quarantine "/Applications/Iron Engine.app"
  EOS
end
