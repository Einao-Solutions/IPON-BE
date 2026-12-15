using Microsoft.IdentityModel.Tokens;
using patentdesign.Models;
using QRCoder;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using PDFtoImage;
using IContainer = QuestPDF.Infrastructure.IContainer;

namespace patentdesign
{
    public class AcknowledgementModelTrademark(Filling model, string url, byte[] image, Receipt receipt) : IDocument
    {
        string nairaSymbol = "\u20A6";
        private Filling model { get; set; } = model;
        private string url { get; set; } = url;
        private Receipt receipt { get; set; } = receipt;

        public void Compose(IDocumentContainer container)
        {
            container.Page(page =>
            {
                page.Margin(30);
                page.Content().Element(ComposeContent);
            });
        }
        static IContainer Block(IContainer container)
        {
            return container
                .Border(1)
                .ShowOnce()
                .MinHeight(20)
                .PaddingVertical(3)
                .PaddingLeft(5)
                .AlignLeft();
        }  
        static IContainer SNBlock(IContainer container)
        {
            return container
                .Border(1)
                .ShowOnce()
                .MaxWidth(30)
                .MinHeight(30)
                .AlignCenter()
                .AlignMiddle();
        }  
        static IContainer HeaderElement(IContainer container)
        {
            return container
                .Border(1)
                .ShowOnce()
                .MinHeight(20)
                .AlignMiddle()
                .Background(Colors.Grey.Lighten3)
                .PaddingVertical(1)
                .PaddingLeft(5);
        }
        static IContainer AttachmentStyle(IContainer container)
        {
            return container
                .ShowOnce()
                .MaxWidth(80)
                .AlignCenter()
                .AlignMiddle();
        }
        void ComposeContent(IContainer container)
        {
            // Check if model and applicants are valid
            if (model?.applicants == null || model.applicants.Count == 0)
            {
                container.PaddingVertical(5)
                    .Column(column =>
                    {
                        column.Item().AlignCenter().Text("Invalid applicant data").FontSize(16).FontColor(Colors.Red.Medium);
                    });
                return;
            }

            container
                .PaddingVertical(5)
                .Column(column =>
                {
                    // Header with coat of arms and ministry information
                    column.Item().Height(60).AlignCenter().Image("assets/logo.png").FitArea();
                    column.Item().AlignCenter().Text("FEDERAL REPUBLIC OF NIGERIA").LineHeight(2).FontFamily(Fonts.TimesNewRoman).FontSize(20).Bold();
                    column.Item().AlignCenter().Text("FEDERAL MINISTRY OF INDUSTRY, TRADE AND INVESTMENT").FontFamily(Fonts.TimesNewRoman).FontSize(14).Bold();
                    column.Item().AlignCenter().Text("COMMERCIAL LAW DEPARTMENT").FontFamily(Fonts.TimesNewRoman).FontSize(14).Bold();
                    column.Item().Height(10);
                    column.Item().AlignCenter().Text("TRADEMARK REGISTRATION ACKNOWLEDGEMENT LETTER").FontColor(Colors.Green.Darken3).FontFamily(Fonts.TimesNewRoman).FontSize(16).ExtraBold();
                    column.Item().Height(25);

                    //Payment Information Section
                    column.Item().Table(table =>
                    {
                        var date = model.FilingDate;
                        var paymentDateText = date.HasValue
                            ? patentdesign.Utils.AppTime.LagosDate(date.Value).ToString("dd MMMM, yyyy")
                            : "-";
                        table.ColumnsDefinition(columns =>
                        {
                            columns.RelativeColumn();
                            columns.RelativeColumn();
                        });

                        table.Cell().ColumnSpan(2).Element(HeaderElement).Text("PAYMENT INFORMATION").FontFamily(Fonts.TimesNewRoman).FontSize(14).Bold();
                        table.Cell().Element(Block).Column(c => {
                            c.Item().Text("Payment Date:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                            c.Item().Text(paymentDateText).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                        });

                        table.Cell().Element(Block).Column(c => {
                            c.Item().Text("Payment ID:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                            c.Item().Text(receipt.rrr).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                        });
                        table.Cell().Element(Block).Column(c => {
                            c.Item().Text("File Number:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                            c.Item().Text(receipt.FileId).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                        });
                        //table.Cell().Element(Block).Column(c => {
                        //    c.Item().Text("Amount Paid:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                        //    c.Item().Text($"{nairaSymbol} {amount}").FontFamily(Fonts.TimesNewRoman);
                        //});
                        table.Cell().Element(Block).Column(c => {
                            c.Item().Text("Fee Title:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                            c.Item().Text("Trademark Registration").FontSize(12).FontFamily(Fonts.TimesNewRoman);
                        });

                    });
                    // Applicant Information Section
                    column.Item().Table(table =>
                    {
                        table.ColumnsDefinition(columns =>
                        {
                            columns.RelativeColumn();
                            columns.RelativeColumn();
                        });
                        table.Cell().ColumnSpan(2).Element(HeaderElement).Text("APPLICANT(S) INFORMATION").FontFamily(Fonts.TimesNewRoman).FontSize(14).Bold();
                        foreach (var applicant in model.applicants)
                        {
                            table.Cell().Element(Block).Column(c => {
                                c.Item().Text("Applicant Name:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                                c.Item().Text(applicant.Name).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                            });
                            table.Cell().Element(Block).Column(c => {
                                c.Item().Text("Applicant Email:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                                c.Item().Text(applicant.Email).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                            });
                            table.Cell().Element(Block).Column(c => {
                                c.Item().Text("Applicant Phone Number:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                                c.Item().Text(applicant.Phone).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                            });
                            table.Cell().Element(Block).Column(c => {
                                c.Item().Text("Applicant Nationality:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                                c.Item().Text(applicant.country).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                            });
                            table.Cell().ColumnSpan(2).Element(Block).Column(c => {
                                c.Item().Text("Applicant Address:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                                c.Item().Text(applicant.Address).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                            });
                        }
                    });
                    // Trademark Information Section
                    column.Item().Table(table =>
                    {
                        var specification = !string.IsNullOrWhiteSpace(model.AdditionalDescription) ? model.AdditionalDescription
                            : !string.IsNullOrWhiteSpace(model.TrademarkSpecification) ? model.TrademarkSpecification
                            : model.TrademarkClassDescription;

                        table.ColumnsDefinition(columns =>
                        {
                            columns.RelativeColumn();
                            columns.RelativeColumn();
                        });

                        table.Cell().ColumnSpan(2).Element(HeaderElement).Text("TRADEMARK INFORMATION").FontFamily(Fonts.TimesNewRoman).FontSize(14).Bold();
                        table.Cell().Element(Block).Column(c => {
                            c.Item().Text("Title:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                            c.Item().Text(model.TitleOfTradeMark).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                        });
                        table.Cell().Element(Block).Column(c => {
                            c.Item().Text("Representation of Trademark:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                            if ((model.TrademarkLogo is TradeMarkLogo.WordandDevice or TradeMarkLogo.Device) &&
                                model.Attachments.FirstOrDefault(e => e.name == "representation") != null &&
                                image != null && image.Length > 0)
                            {
                                try
                                {
                                    byte[] imageBytes = image;
                                    var representation = model.Attachments.First(e => e.name == "representation");

                                    // Convert PDF to image if needed
                                    if (representation.url[0].EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                                    {
                                        using var pdfStream = new MemoryStream(image);
                                        using var imageStream = new MemoryStream();
                                        PDFtoImage.Conversion.SavePng(imageStream, pdfStream, page: 0, options: new RenderOptions { Dpi = 150 });
                                        imageBytes = imageStream.ToArray();
                                    }

                                    c.Item().Height(80).AlignCenter().Image(imageBytes).FitArea();
                                }
                                catch
                                {
                                    c.Item().Text("Unable to display representation").FontSize(12).FontColor(Colors.Red.Medium);
                                }
                            }
                            else
                            {
                                c.Item().Text(model.TrademarkLogo.GetDisplayName()).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                            }
                        });
                        table.Cell().Element(Block).Column(c => {
                            c.Item().Text("Product class:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                            c.Item().Text(model.TrademarkClass).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                        });

                        table.Cell().Element(Block).Column(c => {
                            c.Item().Text("Claims/Disclaimer:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                            if(!model.TrademarkDisclaimer.IsNullOrEmpty())
                                c.Item().Text(model.TrademarkDisclaimer).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                            else
                            {
                                c.Item().Text("N/A").FontSize(12).FontFamily(Fonts.TimesNewRoman);
                            }
                        });
                        table.Cell().ColumnSpan(2).Element(Block).Column(c =>
                        {
                            c.Item().Text("Trademark Specification:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                            c.Item().Text(specification).FontSize(12).FontFamily(Fonts.TimesNewRoman).Justify();
                        });
                    });
                    // Correspondence Information Section
                    column.Item().Table(table =>
                    {
                        table.ColumnsDefinition(columns =>
                        {
                            columns.RelativeColumn();
                            columns.RelativeColumn();
                        });
                        table.Cell().ColumnSpan(2).Element(HeaderElement).Text("CORRESPONDENCE INFORMATION (ADDRESS OF SERVICE)").FontFamily(Fonts.TimesNewRoman).FontSize(14).Bold();
                        table.Cell().Element(Block).Column(c => {
                            c.Item().Text("Name:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                            c.Item().Text(model.Correspondence.name).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                        });
                        table.Cell().Element(Block).Column(c => {
                            c.Item().Text("Address:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                            c.Item().Text(model.Correspondence.address).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                        });
                        table.Cell().Element(Block).Column(c => {
                            c.Item().Text("Email:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                            c.Item().Text(model.Correspondence.email).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                        });
                        table.Cell().Element(Block).Column(c => {
                            c.Item().Text("Phone Number:").FontSize(10).FontFamily(Fonts.TimesNewRoman).SemiBold();
                            c.Item().Text(model.Correspondence.phone).FontSize(12).FontFamily(Fonts.TimesNewRoman);
                        });
                    });
                    column.Item().Height(40);

                    // Notification Message 
                    column.Item().AlignCenter().Text("THIS IS TO NOTIFY YOU THAT YOUR APPLICATION HAS BEEN")
                        .FontFamily(Fonts.TimesNewRoman).FontSize(12).Bold().FontColor(Colors.Green.Darken3);
                    column.Item().AlignCenter().Text("RECEIVED AND IS RECEIVING DUE ATTENTION")
                        .FontFamily(Fonts.TimesNewRoman).FontSize(12).Bold().FontColor(Colors.Green.Darken3);
                });
        }
        //private void GetQrCode(IContainer container)
        //{
        //    using (QRCodeGenerator qrGenerator = new QRCodeGenerator())
        //    using (QRCodeData qrCodeData = qrGenerator.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q))
        //    using (PngByteQRCode qrCode = new PngByteQRCode(qrCodeData))
        //    {
        //        byte[] qrCodeImage = qrCode.GetGraphic(20);
        //        container.Image(qrCodeImage).FitArea();
        //    }
        //}
    }
}