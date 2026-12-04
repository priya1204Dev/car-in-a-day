using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using CarInADay.Api.Contracts;
using CarInADay.Api.IntegrationTests.Infrastructure;
using CarInADay.Domain;
using CarInADay.Infrastructure.Attachments;
using CarInADay.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CarInADay.Api.IntegrationTests.Attachments;

public sealed class AttachmentApiTests(CarApiFactory factory) : IClassFixture<CarApiFactory>
{
    private Task<Scenario> Users() => Scenario.CreateAsync(factory);

    public static byte[] Png(int size = 64) => Pad([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], size);
    public static byte[] Jpg(int size = 64) => Pad([0xFF, 0xD8, 0xFF, 0xE0], size);
    public static byte[] Pdf(int size = 64) => Pad("%PDF-1.7\n"u8.ToArray(), size);
    public static byte[] Heic() => Pad([0, 0, 0, 0x18, .. "ftypheic"u8.ToArray()], 64);
    public static byte[] Exe() => Pad([0x4D, 0x5A, 0x90, 0x00], 256);
    public static byte[] Text() => "Acme Rockets work instruction\nStep 1: inspect weld\n"u8.ToArray();

    public static byte[] Office(string folder)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var w = new StreamWriter(zip.CreateEntry("[Content_Types].xml").Open())) w.Write("<Types/>");
            using (var w = new StreamWriter(zip.CreateEntry($"{folder}document.xml").Open())) w.Write("<doc/>");
        }
        return ms.ToArray();
    }

    private static byte[] Pad(byte[] head, int size)
    {
        var bytes = new byte[Math.Max(size, head.Length)];
        head.CopyTo(bytes, 0);
        for (var i = head.Length; i < bytes.Length; i++) bytes[i] = (byte)'a';
        return bytes;
    }

    public static async Task<HttpResponseMessage> Upload(HttpClient client, int carId, string name, byte[] content)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", name);
        return await client.PostAsync($"/api/cars/{carId}/attachments", form);
    }

    private int StoredFileCount() => Directory.Exists(factory.AttachmentFolder) ? Directory.GetFiles(factory.AttachmentFolder).Length : 0;

    [Fact, Trait("Req", "ATT-01")]
    public async Task Exactly_25_MB_is_accepted_and_one_byte_more_is_rejected()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Open);

        var exact = await Upload(s.Owner, car.Id, "exact.pdf", Pdf((int)AttachmentRules.MaxBytes));
        Assert.Equal(HttpStatusCode.Created, exact.StatusCode);

        var over = await Upload(s.Owner, car.Id, "over.pdf", Pdf((int)AttachmentRules.MaxBytes + 1));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, over.StatusCode);
        Assert.Contains("25 MB", await Scenario.ProblemTitle(over));
    }

    [Fact, Trait("Req", "ATT-01")]
    public async Task A_30_MB_file_is_refused_early_and_nothing_is_stored()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Open);
        var before = StoredFileCount();

        var response = await Upload(s.Owner, car.Id, "big.pdf", Pdf(30 * 1024 * 1024));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("Files must be 25 MB or smaller.", await Scenario.ProblemTitle(response));
        Assert.Equal(before, StoredFileCount());
    }

    public static TheoryData<string, byte[]> AllowedFiles() => new()
    {
        { "photo.jpg", Jpg() },
        { "photo.jpeg", Jpg() },
        { "photo.png", Png() },
        { "photo.heic", Heic() },
        { "instruction.pdf", Pdf() },
        { "report.docx", Office("word/") },
        { "data.xlsx", Office("xl/") },
        { "slides.pptx", Office("ppt/") },
        { "notes.txt", Text() },
        { "data.csv", "batch,defects\nAR-1042,3\n"u8.ToArray() },
    };

    [Theory, Trait("Req", "ATT-03")]
    [MemberData(nameof(AllowedFiles))]
    public async Task Each_allowed_type_is_accepted(string name, byte[] content)
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Open);
        var response = await Upload(s.Owner, car.Id, name, content);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    public static TheoryData<string, byte[]> RejectedFiles() => new()
    {
        { "tool.exe", Exe() },
        { "renamed.pdf", Exe() },
        { "renamed.jpg", Png() },
        { "fake.docx", Office("xl/") },
        { "binary.txt", Pad([0x00, 0x01, 0x02], 32) },
    };

    [Theory, Trait("Req", "ATT-03")]
    [MemberData(nameof(RejectedFiles))]
    public async Task Wrong_types_and_renamed_files_are_rejected_and_nothing_is_stored(string name, byte[] content)
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Open);
        var before = StoredFileCount();

        var response = await Upload(s.Owner, car.Id, name, content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(name, await Scenario.ProblemTitle(response));
        Assert.Equal(before, StoredFileCount());
    }

    [Fact, Trait("Req", "ATT-02")]
    public async Task Twentieth_file_accepted_twenty_first_rejected_and_soft_delete_frees_a_slot()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Open);

        AttachmentInfo? first = null;
        for (var i = 1; i <= 20; i++)
        {
            var ok = await Upload(s.Owner, car.Id, $"photo-{i}.png", Png());
            Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
            first ??= await ok.Content.ReadFromJsonAsync<AttachmentInfo>(Scenario.Json);
        }

        var tooMany = await Upload(s.Owner, car.Id, "photo-21.png", Png());
        Assert.Equal(HttpStatusCode.Conflict, tooMany.StatusCode);

        var removed = await s.Owner.DeleteAsync($"/api/cars/{car.Id}/attachments/{first!.Id}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);

        var again = await Upload(s.Owner, car.Id, "photo-21.png", Png());
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
    }

    [Fact, Trait("Req", "ATT-04"), Trait("Req", "ATT-05")]
    public async Task Stored_under_a_guid_and_downloaded_only_through_the_api()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Open);
        var content = Pdf(1000);
        var info = (await (await Upload(s.Owner, car.Id, "work-instruction.pdf", content)).Content.ReadFromJsonAsync<AttachmentInfo>(Scenario.Json))!;

        using (var scope = factory.Services.CreateScope())
        {
            var row = await scope.ServiceProvider.GetRequiredService<CarDbContext>().Attachments.SingleAsync(a => a.Id == info.Id);
            Assert.True(Guid.TryParseExact(row.StoredName, "N", out _));
            Assert.True(File.Exists(Path.Combine(factory.AttachmentFolder, row.StoredName)));
            Assert.False(File.Exists(Path.Combine(factory.AttachmentFolder, "work-instruction.pdf")));
            Assert.Equal(64, row.Sha256.Length);
        }

        var download = await s.Initiator.GetAsync($"/api/cars/{car.Id}/attachments/{info.Id}");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(content, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());

        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/cars/{car.Id}/attachments/{info.Id}")).StatusCode);
        using var noRole = factory.CreateClient();
        noRole.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.Token([], s.OwnerId));
        Assert.Equal(HttpStatusCode.Forbidden, (await noRole.GetAsync($"/api/cars/{car.Id}/attachments/{info.Id}")).StatusCode);
    }

    [Fact, Trait("Req", "ATT-06")]
    public async Task Unrelated_initiator_cannot_add_but_approver_can()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Open);
        var stranger = await factory.CreateUserAsync($"initiator-s-{Guid.NewGuid():N}"[..20], CarRoles.Initiator);
        using var strangerClient = factory.ClientFor(stranger, CarRoles.Initiator);

        Assert.Equal(HttpStatusCode.Forbidden, (await Upload(strangerClient, car.Id, "a.png", Png())).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Upload(s.Approver, car.Id, "a.png", Png())).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Upload(s.Initiator, car.Id, "b.png", Png())).StatusCode);
    }

    [Fact, Trait("Req", "ATT-07")]
    public async Task Only_uploader_or_approver_can_remove()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Open);
        var info = (await (await Upload(s.Initiator, car.Id, "a.png", Png())).Content.ReadFromJsonAsync<AttachmentInfo>(Scenario.Json))!;

        Assert.Equal(HttpStatusCode.Forbidden, (await s.Owner.DeleteAsync($"/api/cars/{car.Id}/attachments/{info.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await s.Approver.DeleteAsync($"/api/cars/{car.Id}/attachments/{info.Id}")).StatusCode);

        var list = await s.Owner.GetFromJsonAsync<AttachmentInfo[]>($"/api/cars/{car.Id}/attachments", Scenario.Json);
        Assert.DoesNotContain(list!, a => a.Id == info.Id);
    }

    [Fact, Trait("Req", "ATT-06"), Trait("Req", "ATT-07")]
    public async Task Closed_car_rejects_add_and_remove()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Verification);
        var info = (await (await Upload(s.Owner, car.Id, "a.png", Png())).Content.ReadFromJsonAsync<AttachmentInfo>(Scenario.Json))!;
        await s.MoveOkAsync(s.Approver, await s.GetAsync(s.Approver, car.Id), TransitionCode.T6);

        Assert.Equal(HttpStatusCode.Conflict, (await Upload(s.Approver, car.Id, "b.png", Png())).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await s.Approver.DeleteAsync($"/api/cars/{car.Id}/attachments/{info.Id}")).StatusCode);
    }

    [Fact, Trait("Req", "AUD-03")]
    public async Task Add_and_remove_appear_in_history()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Open);
        var info = (await (await Upload(s.Owner, car.Id, "photo.png", Png())).Content.ReadFromJsonAsync<AttachmentInfo>(Scenario.Json))!;
        await s.Owner.DeleteAsync($"/api/cars/{car.Id}/attachments/{info.Id}");

        var history = await s.HistoryAsync(car.Id);
        Assert.Contains(history, h => h.Action == "AttachmentAdded" && h.AttachmentId == info.Id && h.NewValue == "photo.png");
        Assert.Contains(history, h => h.Action == "AttachmentRemoved" && h.AttachmentId == info.Id);
    }

    [Fact, Trait("Req", "ATT-03")]
    public void Text_check_rejects_invalid_utf8()
    {
        using var ms = new MemoryStream([0x41, 0xC3, 0x28, 0x42]);
        Assert.False(AttachmentRules.ContentMatches(".txt", ms));
        using var ok = new MemoryStream(Encoding.UTF8.GetBytes("Grüße aus Acme"));
        Assert.True(AttachmentRules.ContentMatches(".txt", ok));
    }
}
