using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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
    public async Task ImageReadIsBoundedAndCancellableAsync()
    {
        byte[] bytes = [0xff, 0xd8, 0xff, 0];
        using var input = new MemoryStream(bytes);
        FormFile FilePart(int size) => new(input, 0, size, "pictures", "photo.jpg")
            { Headers = new HeaderDictionary(), ContentType = "image/jpeg" };
        var image = await ImageValidationHelper.ReadAndValidateAsync(FilePart(bytes.Length), default);
        Assert.Equal(bytes, image.Bytes);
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
