using System.Text;
using PPS.PdfEngine;

namespace PPS.Tests;

public sealed class PdfFormMetadataServiceTests
{
    [Fact]
    public void EnumeratesWidgetsAndPersistsTextButtonRadioAndChoiceValues()
    {
        var sourcePath = CreateAcroFormPdf();
        var outputPath = Path.Combine(Path.GetTempPath(), $"pps-form-output-{Guid.NewGuid():N}.pdf");

        try
        {
            using (var session = new PdfDocumentSession(sourcePath))
            {
                var fields = session.GetFormFields();
                Assert.Equal(4, fields.Count);

                var textField = Assert.Single(fields.Where(field => field.Name == "FullName"));
                Assert.Equal(PdfFormFieldKind.TextBox, textField.Kind);
                Assert.Equal(1, textField.PageNumber);
                Assert.Equal(20, textField.X, 2);
                Assert.Equal(80, textField.Y, 2);
                Assert.Equal("Initial", textField.Value);

                Assert.Equal(PdfFormFieldKind.CheckBox, Assert.Single(fields.Where(field => field.Name == "Agree")).Kind);
                Assert.Equal(PdfFormFieldKind.RadioButton, Assert.Single(fields.Where(field => field.Name == "Choice")).Kind);

                var combo = Assert.Single(fields.Where(field => field.Name == "Department"));
                Assert.Equal(PdfFormFieldKind.ComboBox, combo.Kind);
                Assert.Equal(2, combo.Options.Count);
                Assert.Contains(combo.Options, option => option.Value == "Finance");
            }

            using (var session = new PdfDocumentSession(sourcePath))
            {
                session.SaveWithMarkups(
                    outputPath,
                    Array.Empty<PdfMarkup>(),
                    new Dictionary<string, string>
                    {
                        ["FullName"] = "Updated Name",
                        ["Agree"] = "Yes",
                        ["Choice"] = "OptionA",
                        ["Department"] = "Finance"
                    });
            }

            using var savedSession = new PdfDocumentSession(outputPath);
            var savedFields = savedSession.GetFormFields();
            Assert.Equal("Updated Name", Assert.Single(savedFields.Where(field => field.Name == "FullName")).Value);
            Assert.Equal("Yes", Assert.Single(savedFields.Where(field => field.Name == "Agree")).Value);
            Assert.Equal("OptionA", Assert.Single(savedFields.Where(field => field.Name == "Choice")).Value);
            Assert.Equal("Finance", Assert.Single(savedFields.Where(field => field.Name == "Department")).Value);
        }
        finally
        {
            if (File.Exists(sourcePath)) File.Delete(sourcePath);
            if (File.Exists(outputPath)) File.Delete(outputPath);
        }
    }

    private static string CreateAcroFormPdf()
    {
        const string pageContent = "";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm 7 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources << >> /Contents 4 0 R /Annots [8 0 R 9 0 R 10 0 R 11 0 R] >>",
            $"<< /Length {Encoding.ASCII.GetByteCount(pageContent)} >>\nstream\n{pageContent}endstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Producer (PPS form test) >>",
            "<< /Fields [8 0 R 9 0 R 10 0 R 11 0 R] /NeedAppearances true >>",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (FullName) /Rect [20 300 140 320] /V (Initial) /P 3 0 R >>",
            "<< /Type /Annot /Subtype /Widget /FT /Btn /T (Agree) /Rect [20 260 40 280] /V /Off /AS /Off /P 3 0 R >>",
            "<< /Type /Annot /Subtype /Widget /FT /Btn /Ff 32768 /T (Choice) /Rect [50 260 70 280] /V /OptionA /AS /OptionA /P 3 0 R >>",
            "<< /Type /Annot /Subtype /Widget /FT /Ch /T (Department) /Opt [(HR) (Finance)] /Rect [20 220 140 244] /V (HR) /P 3 0 R >>"
        };

        var builder = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var index = 0; index < objects.Length; index++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(builder.ToString()));
            builder.Append($"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }

        var xrefOffset = Encoding.ASCII.GetByteCount(builder.ToString());
        builder.Append($"xref\n0 {objects.Length + 1}\n");
        builder.Append("0000000000 65535 f \n");
        foreach (var offset in offsets)
            builder.Append($"{offset:0000000000} 00000 n \n");
        builder.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R /Info 6 0 R >>\n");
        builder.Append($"startxref\n{xrefOffset}\n%%EOF\n");

        var path = Path.Combine(Path.GetTempPath(), $"pps-form-source-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(builder.ToString()));
        return path;
    }
}
