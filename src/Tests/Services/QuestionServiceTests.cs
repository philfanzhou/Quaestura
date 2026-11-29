using Quaestura.Database.Entity;
using Quaestura.Domain.Services;
using Xunit;

namespace Quaestura.Tests.Services;

public class QuestionServiceTests : TestBase
{
    private readonly QuestionService _questionService;

    public QuestionServiceTests()
    {
        _questionService = new QuestionService(_dbContext);
    }

    [Fact]
    public async Task AddAsync_ValidQuestion_ReturnsQuestion()
    {
        var question = new Question
        {
            Subject = 1,
            Grade = 1,
            Level = 1,
            Type = 1
        };
        var content = new QuestionContent
        {
            Content = "Test question content"
        };

        var (resultQuestion, resultContent) = await _questionService.AddAsync("user123", question, content, new List<string>(), 1, 1);

        Assert.NotNull(resultQuestion);
        Assert.NotEqual(Guid.Empty, resultQuestion.Id);
        Assert.NotNull(resultContent);
        Assert.Equal("Test question content", resultContent.Content);
        Assert.Equal("user123", resultQuestion.UserId);
        Assert.Equal(1, resultQuestion.Subject);
        Assert.Equal(1, resultQuestion.Grade);
    }

    [Fact]
    public async Task AddAsync_WithPictures_StoresPicturePaths()
    {
        var question = new Question
        {
            Subject = 1,
            Grade = 1,
        };
        var content = new QuestionContent
        {
            Content = "Question with pictures"
        };
        var picturePaths = new List<string> { "path1.jpg", "path2.jpg" };

        var (resultQuestion, resultContent) = await _questionService.AddAsync("user123", question, content, picturePaths, 1, 1);

        Assert.NotNull(resultQuestion);
        Assert.Contains("path1.jpg", resultQuestion.PicturePaths);
        Assert.Contains("path2.jpg", resultQuestion.PicturePaths);
    }

    [Fact]
    public async Task GetAsync_ExistingQuestion_ReturnsQuestionWithContent()
    {
        var question = new Question { Subject = 1, Grade = 1 };
        var content = new QuestionContent { Content = "Get test" };
        var added = await _questionService.AddAsync("user", question, content, new List<string>(), 1, 1);

        var result = await _questionService.GetAsync(added.question.Id);

        Assert.NotNull(result);
        Assert.Equal(added.question.Id, result.Value.question.Id);
        Assert.Equal("Get test", result.Value.content?.Content);
    }

    [Fact]
    public async Task GetAsync_NonExistingQuestion_ReturnsNull()
    {
        var result = await _questionService.GetAsync(Guid.NewGuid());

        Assert.Null(result);
    }

    [Fact]
    public async Task DeleteAsync_ExistingQuestion_ReturnsTrue()
    {
        var question = new Question { Subject = 1, Grade = 1 };
        var content = new QuestionContent { Content = "ToDelete" };
        var added = await _questionService.AddAsync("user", question, content, new List<string>(), 1, 1);

        var result = await _questionService.DeleteAsync(added.question.Id);

        Assert.True(result);
        var deleted = await _questionService.GetAsync(added.question.Id);
        Assert.Null(deleted);
    }

    [Fact]
    public async Task DeleteAsync_NonExistingQuestion_ReturnsFalse()
    {
        var result = await _questionService.DeleteAsync(Guid.NewGuid());

        Assert.False(result);
    }

    [Fact]
    public async Task GetByIdsAsync_MultipleIds_ReturnsAllQuestions()
    {
        var q1 = new Question { Subject = 1, Grade = 1 };
        var c1 = new QuestionContent { Content = "First" };
        var q2 = new Question { Subject = 1, Grade = 1 };
        var c2 = new QuestionContent { Content = "Second" };
        
        var added1 = await _questionService.AddAsync("user", q1, c1, new List<string>(), 1, 1);
        var added2 = await _questionService.AddAsync("user", q2, c2, new List<string>(), 1, 1);

        var ids = new List<Guid> { added1.question.Id, added2.question.Id };
        var result = await _questionService.GetByIdsAsync(ids);

        Assert.Equal(2, result.Count);
        Assert.Contains(result, x => x.Content?.Content == "First");
        Assert.Contains(result, x => x.Content?.Content == "Second");
    }
}
