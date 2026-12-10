using System.Buffers;
using System.Text;
using System.Xml;

namespace FileAssistant.Core.Engines;

/// <summary>Reads formatted Open XML text runs without loading a document tree.</summary>
public static class OfficeXmlText
{
    public const string WordBody = "word/document.xml";

    public static void AppendRuns(Stream source, StringBuilder text, int limit, CancellationToken token, bool preserveBreaks = false)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true
        };
        using var xml = XmlReader.Create(source, settings);
        var chunk = ArrayPool<char>.Shared.Rent(1024);
        try
        {
            bool inText = false;
            while (text.Length < limit && xml.Read())
            {
                token.ThrowIfCancellationRequested();
                switch (xml.NodeType)
                {
                    case XmlNodeType.Element:
                        if (xml.LocalName == "t") inText = !xml.IsEmptyElement;
                        else if (xml.LocalName is "tab" or "br" or "cr" && text.Length > 0 && !char.IsWhiteSpace(text[^1]))
                            text.Append(preserveBreaks ? (xml.LocalName == "tab" ? '\t' : '\n') : ' ');
                        break;
                    case XmlNodeType.EndElement:
                        if (xml.LocalName == "t") inText = false;
                        else if (xml.LocalName is "p" or "row" or "tr" or "br" or "si" && text.Length > 0 && text[^1] != '\n')
                            text.Append('\n');
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace when inText:
                        int count;
                        while (text.Length < limit && (count = xml.ReadValueChunk(chunk, 0, chunk.Length)) != 0)
                        {
                            token.ThrowIfCancellationRequested();
                            int take = Math.Min(count, limit - text.Length);
                            text.Append(chunk, 0, take);
                            if (take < count) return;
                        }
                        break;
                }
            }
        }
        finally { ArrayPool<char>.Shared.Return(chunk); }
    }
}
