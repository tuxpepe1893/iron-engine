class IronEngine < Formula
  desc "Agentic-friendly game engine with C# scripting, Borealis 3D, and Panorama UI"
  homepage "https://github.com/tuxpepe1893/iron-engine"
  version "0.2.0"
  license "MIT"

  on_linux do
    on_arm do
      url "https://github.com/tuxpepe1893/iron-engine/releases/download/v0.2.0/iron-engine-linux-arm64.tar.gz"
      # Replace with the SHA-256 from SHA256SUMS.txt when publishing v0.2.0.
      sha256 "0000000000000000000000000000000000000000000000000000000000000000"
    end

    on_intel do
      url "https://github.com/tuxpep1893/iron-engine/releases/download/v0.2.0/iron-engine-linux-amd64.tar.gz"
      # Replace with the SHA-256 from SHA256SUMS.txt when publishing v0.2.0.
      sha256 "0000000000000000000000000000000000000000000000000000000000000000"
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
