class IronEngine < Formula
  desc "Agentic-friendly game engine with C# scripting, Borealis 3D, and Panorama UI"
  homepage "https://github.com/tuxpepe1893/iron-engine"
  version "0.2.0"
  license "MIT"

  on_linux do
    on_arm do
      url "https://github.com/tuxpepe1893/iron-engine/releases/download/v0.2.0/iron-engine-linux-arm64.tar.gz"
      sha256 "a5d56be14b3464b647bd2c47a50613801a7e0dcd68f3c69f1b50ad13f5d48dc5"
    end

    on_intel do
      url "https://github.com/tuxpepe1893/iron-engine/releases/download/v0.2.0/iron-engine-linux-amd64.tar.gz"
      sha256 "7dd06305082932e285e593eb77383f7a4a9e126a0b62b255e059629ed88f00e9"
    end
  end

  def install
    libexec.install Dir["*"]
    bin.install_symlink libexec/"iron-engine", libexec/"iron"
  end

  test do
    assert_match "Iron Engine", shell_output("#{bin}/iron-engine --version")
  end
end
