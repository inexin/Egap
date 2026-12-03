namespace Egap.Documents.Pdf;

/// <summary>How a PDF export writes PDF pages placed as pictures (<see cref="PdfExportOptions.PdfPictures"/>).</summary>
public enum PdfPictureMode
{
    /// <summary>Each page goes in as itself, a form XObject with its text, vectors, fonts and images, sharp at any zoom.</summary>
    Vector,

    /// <summary>Each page goes in as an image at <see cref="PdfExportOptions.PdfPictureDpi"/>, holding nothing copied from its file.</summary>
    Raster,
}
