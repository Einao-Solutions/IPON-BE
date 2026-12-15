using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using patentdesign.Controllers;
using patentdesign.Dtos.Response;
using patentdesign.Enums;
using patentdesign.Models;
using patentdesign.Utils;
using Xunit;

namespace patentdesign.Tests.Services
{
    public class ExpiryDateUpdateTests
    {
        private static readonly DateTime AppDate = new(2024, 3, 10, 0, 0, 0, DateTimeKind.Utc);

        private static ClaimsPrincipal Principal(params string[] roles)
        {
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "u1") };
            foreach (var r in roles) claims.Add(new Claim(ClaimTypes.Role, r));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
        }

        [Theory]
        [InlineData("Tech", true)]
        [InlineData("SuperAdmin", true)]
        [InlineData("Staff", false)]
        [InlineData("TrademarkSupport", false)]
        public void CanEditExpiryDate_OnlyTechOrSuperAdmin(string role, bool expected)
        {
            Assert.Equal(expected, ExpiryDateRules.CanEditExpiryDate(Principal(role)));
        }

        [Fact]
        public async Task Controller_ReturnsForbidden_WhenStaffChangesExpiryDate()
        {
            var controller = new AdminController(null!)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext { User = Principal("Staff") }
                }
            };
            var dto = new UpdateApplicationHistoryDto
            {
                FileNumber = "F/TM/O/2024/1",
                ApplicationId = "a1",
                ExpiryDate = AppDate.AddYears(14)
            };

            var result = await controller.UpdateApplicationHistory(dto);
            var status = Assert.IsType<ObjectResult>(result);
            Assert.Equal(StatusCodes.Status403Forbidden, status.StatusCode);
        }

        [Fact]
        public async Task Controller_ReturnsForbidden_WhenTechUsesAvsMode()
        {
            var controller = new AdminController(null!)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext { User = Principal("Tech") }
                }
            };
            var dto = new UpdateApplicationHistoryDto { ReferenceNumber = "AVS-1", ApplicationId = "a1" };

            var result = await controller.UpdateApplicationHistory(dto);
            var status = Assert.IsType<ObjectResult>(result);
            Assert.Equal(StatusCodes.Status403Forbidden, status.StatusCode);
        }

        [Fact]
        public void Dto_ExpiryDateIsOptional()
        {
            var dto = JsonSerializer.Deserialize<UpdateApplicationHistoryDto>(
                "{\"fileNumber\":\"F/TM/O/2024/1\",\"applicationId\":\"a1\",\"currentStatus\":10}",
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            Assert.Null(dto.ExpiryDate);

            var withExpiry = JsonSerializer.Deserialize<UpdateApplicationHistoryDto>(
                "{\"applicationId\":\"a1\",\"expiryDate\":\"2038-03-10T00:00:00.000Z\"}",
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            Assert.Equal(new DateOnly(2038, 3, 10), DateOnly.FromDateTime(withExpiry.ExpiryDate!.Value));
        }

        [Fact]
        public void Validate_RejectsNonTrademarkFiles()
        {
            Assert.Equal(ExpiryDateRules.NotTrademarkMessage,
                ExpiryDateRules.Validate(FileTypes.Patent, FormApplicationTypes.NewApplication, AppDate, AppDate.AddYears(1)));
            Assert.Equal(ExpiryDateRules.NotTrademarkMessage,
                ExpiryDateRules.Validate(null, FormApplicationTypes.NewApplication, AppDate, AppDate.AddYears(1)));
        }

        [Fact]
        public void Validate_RejectsNonRegistrationOrRenewalEntries()
        {
            Assert.Equal(ExpiryDateRules.WrongEntryTypeMessage,
                ExpiryDateRules.Validate(FileTypes.TradeMark, FormApplicationTypes.Assignment, AppDate, AppDate.AddYears(1)));
        }

        [Fact]
        public void Validate_RejectsExpiryNotAfterApplicationDate()
        {
            Assert.Equal(ExpiryDateRules.NotAfterApplicationDateMessage,
                ExpiryDateRules.Validate(FileTypes.TradeMark, FormApplicationTypes.LicenseRenewal, AppDate, AppDate));
            Assert.Equal(ExpiryDateRules.NotAfterApplicationDateMessage,
                ExpiryDateRules.Validate(FileTypes.TradeMark, FormApplicationTypes.LicenseRenewal, AppDate, AppDate.AddDays(-1)));
            Assert.Equal(ExpiryDateRules.NotAfterApplicationDateMessage,
                ExpiryDateRules.Validate(FileTypes.TradeMark, FormApplicationTypes.LicenseRenewal, AppDate, default(DateTime)));
        }

        [Theory]
        [InlineData(FormApplicationTypes.NewApplication)]
        [InlineData(FormApplicationTypes.LicenseRenewal)]
        public void Validate_AcceptsValidTrademarkEntries(FormApplicationTypes type)
        {
            Assert.Null(ExpiryDateRules.Validate(FileTypes.TradeMark, type, AppDate, AppDate.AddYears(14)));
        }

        [Fact]
        public void BuildAudit_RecordsExpiryChange()
        {
            var file = new Filling { FileId = "F/TM/O/2024/1", Type = FileTypes.TradeMark, TitleOfTradeMark = "ACME" };
            var ts = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            var audit = ExpiryDateRules.BuildAudit(file, "a1", new DateOnly(2031, 3, 10), new DateOnly(2038, 3, 10), "u1", "Jane Doe", ts);

            Assert.Equal("F/TM/O/2024/1", audit.FileNumber);
            Assert.Equal("a1", audit.ApplicationId);
            Assert.Equal("ExpiryDate", audit.Field);
            Assert.Equal("2031-03-10", audit.OldValue);
            Assert.Equal("2038-03-10", audit.NewValue);
            Assert.Equal("u1", audit.AdminId);
            Assert.Equal("Jane Doe", audit.AdminName);
            Assert.Equal(ts, audit.DateUpdated);
            Assert.Equal(FileTypes.TradeMark, audit.FileType);
        }

        [Fact]
        public void ApplicationInfo_SerializesExpiryDateAsIso()
        {
            var json = JsonSerializer.Serialize(new ApplicationInfo { ExpiryDate = new DateOnly(2038, 3, 10) });
            Assert.Contains("\"expiryDate\":\"2038-03-10T00:00:00Z\"", json);

            var nullJson = JsonSerializer.Serialize(new ApplicationInfo());
            Assert.Contains("\"expiryDate\":null", nullJson);
        }

        [Fact]
        public void UpdateStatus_AcceptsReturnedExpiryDatesAndDateOnlyValues()
        {
            var applicationJson = JsonSerializer.Serialize(new ApplicationInfo { ExpiryDate = new DateOnly(2038, 3, 10) });
            using var application = JsonDocument.Parse(applicationJson);
            var expiry = application.RootElement.GetProperty("expiryDate").GetRawText();
            var payload = $"{{\"fileId\":\"file-1\",\"applicationId\":\"app-1\",\"dates\":[{expiry},null,\"2040-04-11\",\"2041-05-12T00:00:00.000Z\"]}}";

            var data = JsonSerializer.Deserialize<UpdateDataType>(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

            Assert.Equal("file-1", data.fileId);
            Assert.Equal("app-1", data.applicationId);
            Assert.Equal(new DateOnly?[] { new(2038, 3, 10), null, new(2040, 4, 11), new(2041, 5, 12) }, data.dates);
        }

        [Theory]
        [InlineData("null")]
        [InlineData("[]")]
        public void UpdateStatus_AcceptsEmptyOrNullDates(string dates)
        {
            var data = JsonSerializer.Deserialize<UpdateDataType>($"{{\"dates\":{dates}}}")!;
            if (dates == "null") Assert.Null(data.dates);
            else Assert.Empty(data.dates!);
        }

        [Theory]
        [InlineData("\"invalid\"")]
        [InlineData("\"2038-02-30\"")]
        [InlineData("42")]
        public void UpdateStatus_RejectsInvalidExpiryDates(string date)
        {
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UpdateDataType>($"{{\"dates\":[{date}]}}"));
        }
    }
}

