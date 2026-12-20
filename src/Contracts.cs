using System.Drawing;
using System.IO;
using System.Threading;

namespace SkydiveVoice
{
    // Shared by the baseline and the independent implementations. Owned by the host.
    internal interface ITextRecognizer
    {
        string Read(Bitmap image);
    }

    internal interface IVoiceOutput
    {
        void Speak(string text, CancellationToken cancel);
        void Synthesize(string text, Stream wave);
    }
}
