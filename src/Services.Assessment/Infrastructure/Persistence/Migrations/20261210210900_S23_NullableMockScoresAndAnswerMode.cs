using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace YourInterview.Services.Assessment.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S23_NullableMockScoresAndAnswerMode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AnswerMode",
                schema: "assessment",
                table: "mock_questions",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "text");

            migrationBuilder.AddColumn<string>(
                name: "SpeechScoresJson",
                schema: "assessment",
                table: "mock_questions",
                type: "jsonb",
                nullable: true);

            // S23 数据步:打字作答(无录音)的口述三维是旧版猜测值,一律清为 NULL,
            // 并按剩余维度重算 mock_sessions.OverallScore(总分 = 非空维度均值,与领域口径一致)。
            // 影响行数以 NOTICE 记录到迁移日志。
            migrationBuilder.Sql(@"
DO $$
DECLARE n integer;
BEGIN
  UPDATE assessment.mock_questions
     SET score_pronunciation = NULL, score_fluency = NULL, score_sentence_integrity = NULL
   WHERE ""AnswerAudioPath"" IS NULL
     AND (score_pronunciation IS NOT NULL OR score_fluency IS NOT NULL OR score_sentence_integrity IS NOT NULL);
  GET DIAGNOSTICS n = ROW_COUNT;
  RAISE NOTICE 'S23: cleared speaking scores on % typed answers', n;

  UPDATE assessment.mock_sessions s
     SET ""OverallScore"" = r.overall
    FROM (
      SELECT q.""SessionId"" AS sid, ROUND(AVG(qo.v))::int AS overall
        FROM assessment.mock_questions q
        CROSS JOIN LATERAL (
          SELECT AVG(x) AS v
            FROM unnest(ARRAY[q.score_pronunciation, q.score_fluency, q.score_sentence_integrity,
                              q.score_structure, q.score_technical_depth, q.score_relevance]::int[]) AS x
           WHERE x IS NOT NULL
        ) qo
       WHERE q.score_structure IS NOT NULL AND qo.v IS NOT NULL
       GROUP BY q.""SessionId""
    ) r
   WHERE s.""Id"" = r.sid AND s.""OverallScore"" IS NOT NULL;
  GET DIAGNOSTICS n = ROW_COUNT;
  RAISE NOTICE 'S23: recomputed OverallScore on % sessions', n;
END $$;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AnswerMode",
                schema: "assessment",
                table: "mock_questions");

            migrationBuilder.DropColumn(
                name: "SpeechScoresJson",
                schema: "assessment",
                table: "mock_questions");
        }
    }
}
