namespace HhAutoApplier.Application.Dtos;

// Answered — письма, в которые вписан хоть один ответ; StoppedBy — почему остановились раньше
public record LetterAnswersResultDto(int Answered, int Failed, string? StoppedBy);
