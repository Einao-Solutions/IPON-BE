using CloudinaryDotNet.Actions;
using patentdesign.Models;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using System;
using System.Linq;

namespace patentdesign
{
    /// <summary>
    /// Generates the two?page Patent Acceptance Letter PDF that visually matches the
    /// "StatusSearchReport" sample layout (stacked label?value pairs inside bordered
    /// boxes with section headers spanning two columns).
    /// </summary>
    public class AcceptanceModelPatent : IDocument
    {
        /*???????????????????????????????????????????????
         *  STATE
         *??????????????????????????????????????????????*/
        private readonly Filling model;
        private readonly string url;
        private readonly byte[] signatureUrl;
        private readonly string examinerName;
        private readonly DateTime? approvalDate;

        public AcceptanceModelPatent(
            Filling model,
            string url,
            byte[] signatureUrl,
            string examinerName,
            DateTime? approvalDate = null)
        {
            this.model = model;
            this.url = url;
            this.signatureUrl = signatureUrl;
            this.examinerName = examinerName;
            this.approvalDate = approvalDate;
        }

        public DocumentMetadata GetMetadata() => DocumentMetadata.Default;

        /*???????????????????????????????????????????????
         *  PAGE COMPOSITION
         *??????????????????????????????????????????????*/
        public void Compose(IDocumentContainer container)
        {
            container.Page(page =>
            {
                page.Margin(30);
                page.Content().Element(ComposeContent);
            });
        }

        /*???????????????????????????????????????????????
         *  STYLE HELPERS
         *??????????????????????????????????????????????*/
        private static IContainer Box(IContainer c) => c
            .Border(1)
            .Padding(5)
            .AlignLeft();

        private static IContainer Header(IContainer c) => c
            .Border(1)
            //.Padding(5)
            .Background(Colors.Grey.Lighten1);

        private static void WriteText(IContainer cell, string text)
        {
            bool placeholder = text == "N/A";
            cell.Text(text)
                .FontFamily(Fonts.TimesNewRoman)
                .FontSize(12)
                .Italic(placeholder)
                .FontColor(placeholder ? Colors.Black : Colors.Black);
        }

        private static string F(object? v) => v switch
        {
            null => "N/A",
            string s when string.IsNullOrWhiteSpace(s) => "N/A",
            DateTime dt when dt == default => "N/A",
            DateTime dt => dt.ToString("dd MMMM, yyyy"),
            _ => v.ToString() ?? "N/A"
        };

        /*???????????????????????????????????????????????
         *  MAIN COLUMN
         *??????????????????????????????????????????????*/
        private void ComposeContent(IContainer container)
        {
            container.Column(col =>
            {
                /*???????? Header (logo & titles) ????????*/
                col.Item().Height(60).AlignCenter().PaddingBottom(10).Image("assets/logo.png").FitArea();
                col.Item().AlignCenter().PaddingBottom(10).Text("FEDERAL REPUBLIC OF NIGERIA").FontFamily(Fonts.TimesNewRoman).FontSize(20).Bold();
                col.Item().AlignCenter().Text("FEDERAL MINISTRY OF INDUSTRY, TRADE AND INVESTMENT").FontFamily(Fonts.TimesNewRoman).FontSize(14);
                col.Item().AlignCenter().PaddingBottom(10).Text("COMMERCIAL LAW DEPARTMENT").FontFamily(Fonts.TimesNewRoman).FontSize(14);
                col.Item().AlignCenter().Text("PATENT ACCEPTANCE LETTER").FontFamily(Fonts.TimesNewRoman).FontSize(16).FontColor(Colors.Green.Darken3).ExtraBold();
                col.Item().Height(10);

                /*???????? FILE INFORMATION ?????????*/
                TwoColumnSection(col, "FILE INFORMATION", new[]
                {
                    ("Filing date:",      model.ApplicationHistory?.FirstOrDefault() is { } filing ? patentdesign.Utils.AppTime.LagosDate(filing.ApplicationDate).ToString("dd MMMM, yyyy") : "N/A"),
                    ("File number:",      F(model.FileId)),
                    ("Acceptance Date:",  F(approvalDate)),
                    ("Payment ID:",       F(model.ApplicationHistory?.FirstOrDefault().PaymentId)),
                });

                /*???????? PATENT INFORMATION ?????????*/
                col.Item().Element(Header).Text("PATENT INFORMATION").FontFamily(Fonts.TimesNewRoman).FontSize(14).Bold();
                FullWidthBox(col, "Title Of Invention:", F(model.TitleOfInvention));
                TwoColumnSection(col, string.Empty, new[]
                {
                    ("Application Type:", F(model.PatentApplicationType)),
                    ("Patent type:",  $"{F(model.PatentType)} - {F(model.FileOrigin)}")
                });
                FullWidthBox(col, "Abstract:", F(model.PatentAbstract));

                // Only show priority sections if PatentType is NOT Non_Conventional
                if (model.PatentType != PatentTypes.Non_Conventional)
                {
                    // FIRST PRIORITY INFO
                    var firstPriorityList = model.FirstPriorityInfo ?? new();
                    if (firstPriorityList.Count > 0)
                    {
                        col.Item().Element(Header).Text("FIRST PRIORITY INFORMATION")
                            .FontFamily(Fonts.TimesNewRoman).FontSize(14).Bold();

                        for (int i = 0; i < firstPriorityList.Count; i++)
                            RenderPriorityEntry(col, i + 1, firstPriorityList[i]);
                    }

                    // PRIORITY INFO
                    var priorityList = model.PriorityInfo ?? new();
                    if (priorityList.Count > 0)
                    {
                        col.Item().Element(Header).Text("PRIORITY INFORMATION")
                            .FontFamily(Fonts.TimesNewRoman).FontSize(14).Bold();

                        for (int i = 0; i < priorityList.Count; i++)
                            RenderPriorityEntry(col, i + 1, priorityList[i]);
                    }
                }

                /*???????? APPLICANT INFORMATION ?????????*/
                col.Item().Element(Header).Text("APPLICANT INFORMATION").FontFamily(Fonts.TimesNewRoman).FontSize(14).Bold();
                if (model.applicants != null && model.applicants.Count > 0)
                {
                    foreach (var applicant in model.applicants)
                    {
                        TwoColumnSection(col, string.Empty, new[]
                        {
                            ("Name:",         F(applicant?.Name)),
                            ("Email:",        F(applicant?.Email)),
                            ("Phone number:", F(applicant?.Phone)),
                            ("State:",        F(applicant?.State)),
                            ("Address:",      F(applicant?.Address)),
                            ("Nationality:",  F(applicant?.country))
                        });
                    }
                }
                else
                {
                    TwoColumnSection(col, string.Empty, new[]
                    {
                        ("Name:",         "N/A"),
                        ("Email:",        "N/A"),
                        ("Phone number:", "N/A"),
                        ("State:",        "N/A"),
                        ("Address:",      "N/A"),
                        ("Nationality:",  "N/A")
                    });
                }


                /*???????? PATENT INVENTORS ?????????*/

                col.Item().Element(Header).Text("PATENT INVENTORS")
                .FontFamily(Fonts.TimesNewRoman).FontSize(14).Bold();

                if (model.Inventors != null && model.Inventors.Count > 0)
                {
                    int inventorCount = 1;
                    foreach (var inv in model.Inventors)
                    {
                        col.Item().Element(Box).Column(c2 =>
                        {
                            c2.Item().Text(t =>
                            {
                                t.Span($"{inventorCount}. Name: ").FontFamily(Fonts.TimesNewRoman).FontSize(10).Bold();
                                t.Span(F(inv?.Name)).FontFamily(Fonts.TimesNewRoman).FontSize(10);
                            });

                            c2.Item().Text(t =>
                            {
                                t.Span("Email: ").FontFamily(Fonts.TimesNewRoman).FontSize(10).Bold();
                                t.Span(F(inv?.Email)).FontFamily(Fonts.TimesNewRoman).FontSize(10);
                            });

                            c2.Item().Text(t =>
                            {
                                t.Span("Phone number: ").FontFamily(Fonts.TimesNewRoman).FontSize(10).Bold();
                                t.Span(F(inv?.Phone)).FontFamily(Fonts.TimesNewRoman).FontSize(10);
                            });

                            c2.Item().Text(t =>
                            {
                                t.Span("Nationality: ").FontFamily(Fonts.TimesNewRoman).FontSize(10).Bold();
                                t.Span(F(inv?.country)).FontFamily(Fonts.TimesNewRoman).FontSize(10);
                            });

                            c2.Item().Text(t =>
                            {
                                t.Span("Address: ").FontFamily(Fonts.TimesNewRoman).FontSize(10).Bold();
                                t.Span(F(inv?.Address)).FontFamily(Fonts.TimesNewRoman).FontSize(10);
                            });
                        });

                        inventorCount++;
                    }
                }
                else
                {
                    col.Item().Element(Box).Column(c2 =>
                    {
                        c2.Item().Text(t =>
                        {
                            t.Span("1. Name: ").FontFamily(Fonts.TimesNewRoman).FontSize(10).Bold();
                            t.Span("N/A").FontFamily(Fonts.TimesNewRoman).FontSize(10);
                        });

                        c2.Item().Text(t =>
                        {
                            t.Span("Email: ").FontFamily(Fonts.TimesNewRoman).FontSize(10).Bold();
                            t.Span("N/A").FontFamily(Fonts.TimesNewRoman).FontSize(10);
                        });

                        c2.Item().Text(t =>
                        {
                            t.Span("Phone number: ").FontFamily(Fonts.TimesNewRoman).FontSize(10).Bold();
                            t.Span("N/A").FontFamily(Fonts.TimesNewRoman).FontSize(10);
                        });

                        c2.Item().Text(t =>
                        {
                            t.Span("Nationality: ").FontFamily(Fonts.TimesNewRoman).FontSize(10).Bold();
                            t.Span("N/A").FontFamily(Fonts.TimesNewRoman).FontSize(10);
                        });

                        c2.Item().Text(t =>
                        {
                            t.Span("Address: ").FontFamily(Fonts.TimesNewRoman).FontSize(10).Bold();
                            t.Span("N/A").FontFamily(Fonts.TimesNewRoman).FontSize(10);
                        });
                    });
                }

                /*???????? CORRESPONDENCE INFORMATION ?????????*/
                TwoColumnSection(col, "CORRESPONDENCE INFORMATION", new[]
                {
                    ("Name:",          F(model.Correspondence.name)),
                    ("Email:",         F(model.Correspondence.email)),
                    ("Phone Number:",  F(model.Correspondence.phone)),
                    ("State:",         F(model.Correspondence.state)),
                    ("Address:",       F(model.Correspondence.address)),
                    ("Nationality:",   F(model.Correspondence.Nationality))
                });

                ///*???????? DRAWING ?????????*/
                // DRAWING (only render if there is at least one "drawings" attachment)
                if (model.Attachments != null && model.Attachments.Any(a => a.name == "patentDrawing"))
                {
                    col.Item().Element(Header).Text("DRAWING")
                        .FontFamily(Fonts.TimesNewRoman).FontSize(14).Bold();

                    FullWidthBox(col, "Drawing:", "Attached");
                }

                //EXAMINER INFO
                col.Item().Element(Header).Text("EXAMINER INFORMATION").FontFamily(Fonts.TimesNewRoman).FontSize(14).Bold();
                FullWidthBox(col, "Name:", F(model.ApplicationHistory?.FirstOrDefault()?.StatusHistory?.FirstOrDefault(sh => sh.beforeStatus == ApplicationStatuses.AwaitingExaminer)?.User));
                

                /*???????? ATTACHMENTS ?????????*/
                col.Item().Element(Header).Text("ATTACHMENTS").FontFamily(Fonts.TimesNewRoman).FontSize(14).Bold();

                if (model.Attachments != null && model.Attachments.Count > 0)
                {
                    int attCount = 1;
                    foreach (var att in model.Attachments)
                    {
                        string name = !string.IsNullOrWhiteSpace(att.name) ? att.name : $"Attachment {attCount}";
                        FullWidthBox(col, "Name:", name);
                        attCount++;
                    }
                }
                else
                {
                    FullWidthBox(col, "Name:", "N/A");
                }

                /*???????? Footer note ?????????*/
                col.Item().AlignCenter().PaddingTop(30).Text("YOUR APPLICATION HAS BEEN ACCEPTED AND CERTIFICATE IS BEING PROCESSED")
                    .FontFamily(Fonts.TimesNewRoman).Bold().FontColor(Colors.Green.Darken2);
            });
        }

        /*???????????????????????????????????????????????
         *  LAYOUT HELPERS
         *??????????????????????????????????????????????*/
        private static void TwoColumnSection(ColumnDescriptor col, string title, (string Label, string Value)[] pairs)
        {
            if (!string.IsNullOrWhiteSpace(title))
                col.Item().Element(Header).Text(title).FontFamily(Fonts.TimesNewRoman).FontSize(14).Bold();

            for (int i = 0; i < pairs.Length; i += 2)
            {
                col.Item().Row(row =>
                {
                    // Left cell
                    row.RelativeItem().Element(Box).Column(c2 =>
                    {
                        c2.Item().Text(pairs[i].Label).FontFamily(Fonts.TimesNewRoman).FontSize(10).Bold();
                        WriteText(c2.Item(), pairs[i].Value);
                    });

                    // Right cell (if any)
                    if (i + 1 < pairs.Length)
                    {
                        row.RelativeItem().Element(Box).Column(c2 =>
                        {
                            c2.Item().Text(pairs[i + 1].Label).FontFamily(Fonts.TimesNewRoman).FontSize(10).Bold();
                            WriteText(c2.Item(), pairs[i + 1].Value);
                        });
                    }
                    else
                    {
                        row.RelativeItem();
                    }
                });
            }
        }

        private static void FullWidthBox(ColumnDescriptor col, string label, string value)
        {
            col.Item().Element(Box).Column(c2 =>
            {
                if (!string.IsNullOrEmpty(label))
                    c2.Item().Text(label).FontFamily(Fonts.TimesNewRoman).FontSize(10).Bold();
                WriteText(c2.Item(), value);
            });
        }

        private static void RenderPriorityEntry(ColumnDescriptor col, int index, PriorityInfo? p)
        {
            col.Item().Row(r =>
            {
                r.RelativeItem().Element(Box).Column(c2 =>
                {
                    c2.Item().Text($"{index}. Application Number:").FontFamily(Fonts.TimesNewRoman).FontSize(10).Bold();
                    WriteText(c2.Item(), F(p?.number));
                });
                r.RelativeItem().Element(Box).Column(c2 =>
                {
                    c2.Item().Text("Country:").FontFamily(Fonts.TimesNewRoman).FontSize(10).Bold();
                    WriteText(c2.Item(), F(p?.Country));
                });
            });

            
            FullWidthBox(col, "Date:", F(p?.Date));
        }
    }
}
