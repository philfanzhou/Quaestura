using System;

namespace Quaestura.Domain.Services;

public sealed class EmptyQuestionEdit() : Exception("The edit would remove the question's last stem or picture.");
