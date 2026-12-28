using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Quaestura.Common.Oss;
using Quaestura.Database.Entity;
using Quaestura.Domain.Services;
using Xunit;
using Microsoft.AspNetCore.Http;
using Quaestura.Service.Validation;

namespace Quaestura.Tests.Services;

public class QuestionServiceAdditionalTests : TestBase
{
    private readonly QuestionService _questionService;

    public QuestionServiceAdditionalTests()
    {
        _questionService = new QuestionService(_dbContext);
    }

    [Fact]
    public async Task DisconnectedReaderStopsEvenForTrackedQuestions()
    {
        var question = new Question();
        _dbContext.Questions.Add(question);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _questionService.GetAsync(question.Id, new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task PictureReplacementRetiresOnlyExclusiveFilesFromThePreviousVersion()
    {
        static string Upload() => $"questions/2026/01/05/{Guid.NewGuid():N}/0_qv2_{Guid.NewGuid():N}.jpg";
        var old = Upload();
        var retained = Upload();
        var next = Upload();
        var history = old.Replace("_qv2_", "_q_");
        var (question, _) = await _questionService.AddAsync("fixture", new Question(), null,
            [old, history, "shared/file.jpg", retained], 2, 7);
        _dbContext.ChangeTracker.Clear();
        var edit = new Question { Id = question.Id, Subject = 2, Grade = 7 };
        var result = await _questionService.UpdateWithPicturesAsync(edit, null,
            () => Task.FromResult<List<string>?>([retained, next]), 2);

        Assert.True(result.Updated);
        Assert.Equal(old, Assert.Single(result.RetiredPictures));
        Assert.False(QuestionUploadKey.IsExclusiveUpload(old.Replace("questions/", "uploads/")));
        Assert.False(QuestionUploadKey.IsExclusiveUpload(old.Replace("2026/", "../")));
    }

    [Fact]
    public async Task ValidatedRasterPartsReopenAtTheirOwnOffset()
    {
        byte[] first = [0xff, 0xd8, 0xff, 1, 2, 3, 4, 5, 6, 7];
        byte[] second = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 8, 9];
        using var request = new MemoryStream([.. first, .. second]);
        FormFile Part(long offset, long size) => new(request, offset, size, "pictures", "img")
        { Headers = new HeaderDictionary(), ContentType = "application/octet-stream" };
        var one = await ImageValidationHelper.ReadAndValidateAsync(Part(0, first.Length), default);
        var two = await ImageValidationHelper.ReadAndValidateAsync(Part(first.Length, second.Length), default);
        foreach (var (image, expected) in new[] { (one, first), (two, second) })
        {
            using var input = image.Open();
            using var output = new MemoryStream();
            await input.CopyToAsync(output);
            Assert.Equal(expected, output.ToArray());
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ImageValidationHelper.ReadAndValidateAsync(Part(first.Length, second.Length + 1), default));
    }

    [Fact]
    public async Task ImageReadIsBoundedAndCancellableAsync()
    {
        byte[] bytes = [0xff, 0xd8, 0xff, 0];
        using var input = new MemoryStream(bytes);
        FormFile FilePart(int size) => new(input, 0, size, "pictures", "photo.jpg")
        { Headers = new HeaderDictionary(), ContentType = "image/jpeg" };
        var image = await ImageValidationHelper.ReadAndValidateAsync(FilePart(bytes.Length), default);
        using var actual = image.Open();
        using var output = new MemoryStream();
        await actual.CopyToAsync(output);
        Assert.Equal(bytes, output.ToArray());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ImageValidationHelper.ReadAndValidateAsync(FilePart(bytes.Length + 1), default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ImageValidationHelper.ReadAndValidateAsync(FilePart(bytes.Length), new(true)));
    }

    [Fact]
    public async Task AddAsync_NullEntity_ThrowsArgumentNullException()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => _questionService.AddAsync("user", null!, null!, new List<string>(), 1, 1));
    }

    [Fact]
    public async Task AddAsync_EmptyContentAndNoPictures_ThrowsArgumentNullException()
    {
        var question = new Question { Subject = 1, Grade = 1 };

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => _questionService.AddAsync("user", question, null!, new List<string>(), 1, 1));
    }

    [Fact]
    public async Task AddAsync_WithOnlyPictures_NoContent_CreatesQuestion()
    {
        var question = new Question { Subject = 1, Grade = 1 };
        var picturePaths = new List<string> { "img1.jpg" };

        var (resultQuestion, resultContent) = await _questionService.AddAsync("user", question, null, picturePaths, 1, 1);

        Assert.NotNull(resultQuestion);
        Assert.Null(resultContent);
        Assert.Contains("img1.jpg", resultQuestion.PicturePaths);
    }

    [Fact]
    public async Task AddAsync_SetsCreatedAtAndUpdatedAt()
    {
        var question = new Question { Subject = 1, Grade = 1 };
        var content = new QuestionContent { Content = "Time test" };
        var beforeAdd = DateTimeOffset.UtcNow;

        var (resultQuestion, _) = await _questionService.AddAsync("user", question, content, new List<string>(), 1, 1);

        Assert.True(resultQuestion.CreatedAt >= beforeAdd);
        Assert.True(resultQuestion.UpdatedAt >= beforeAdd);
    }

    [Fact]
    public async Task AddAsync_SetsUserIdAndSubjectAndGrade()
    {
        var question = new Question { Subject = 3, Grade = 5 };
        var content = new QuestionContent { Content = "Fields test" };

        var (resultQuestion, _) = await _questionService.AddAsync("testUser", question, content, new List<string>(), 3, 5);

        Assert.Equal("testUser", resultQuestion.UserId);
        Assert.Equal(3, resultQuestion.Subject);
        Assert.Equal(5, resultQuestion.Grade);
    }

    [Fact]
    public async Task AddAsync_Content_SetsQuestionId()
    {
        var question = new Question { Subject = 1, Grade = 1 };
        var content = new QuestionContent { Content = "Content link test" };

        var (resultQuestion, resultContent) = await _questionService.AddAsync("user", question, content, new List<string>(), 1, 1);

        Assert.Equal(resultQuestion.Id, resultContent!.QuestionId);
    }

    [Fact]
    public async Task DeleteAsync_AlreadyDeleted_ReturnsFalse()
    {
        var question = new Question { Subject = 1, Grade = 1 };
        var content = new QuestionContent { Content = "Double delete test" };
        var added = await _questionService.AddAsync("user", question, content, new List<string>(), 1, 1);

        await _questionService.DeleteAsync(added.question.Id);
        var result = await _questionService.DeleteAsync(added.question.Id);

        Assert.False(result);
    }

    [Fact]
    public async Task GetByIdsAsync_EmptyList_ReturnsEmptyList()
    {
        var result = await _questionService.GetByIdsAsync(new List<Guid>());

        Assert.Empty(result);
    }

    [Fact]
    public async Task GetByIdsAsync_NonExistingIds_ReturnsEmptyList()
    {
        var result = await _questionService.GetByIdsAsync(new List<Guid> { Guid.NewGuid() });

        Assert.Empty(result);
    }

    [Fact]
    public async Task GetByIdsAsync_MixedExistingAndNonExisting_ReturnsOnlyExisting()
    {
        var q = new Question { Subject = 1, Grade = 1 };
        var c = new QuestionContent { Content = "Existing" };
        var added = await _questionService.AddAsync("user", q, c, new List<string>(), 1, 1);

        var result = await _questionService.GetByIdsAsync(new List<Guid> { added.question.Id, Guid.NewGuid() });

        Assert.Single(result);
        Assert.Equal("Existing", result[0].Content?.Content);
    }

    [Fact]
    public async Task GetByIdsAsync_DuplicateIds_ReturnsQuestionOnce()
    {
        var q = new Question { Subject = 1, Grade = 1 };
        var c = new QuestionContent { Content = "Existing" };
        var added = await _questionService.AddAsync("user", q, c, new List<string>(), 1, 1);

        var result = await _questionService.GetByIdsAsync(new List<Guid>
        {
            added.question.Id, added.question.Id, added.question.Id
        });

        Assert.Single(result);
        Assert.Equal(added.question.Id, result[0].Question.Id);
        Assert.Equal("Existing", result[0].Content?.Content);
    }

    [Fact]
    public async Task GetAsync_AfterDelete_ReturnsNull()
    {
        var question = new Question { Subject = 1, Grade = 1 };
        var content = new QuestionContent { Content = "To be deleted" };
        var added = await _questionService.AddAsync("user", question, content, new List<string>(), 1, 1);

        await _questionService.DeleteAsync(added.question.Id);
        var result = await _questionService.GetAsync(added.question.Id);

        Assert.Null(result);
    }

}
