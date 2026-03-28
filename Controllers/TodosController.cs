using Microsoft.AspNetCore.Mvc;
using System.Security.Cryptography;
using System.Text;
using TodoApi.Models;

namespace TodoApi.Controllers;

// ── DTO for incoming POST with Proof-of-Work nonce ────────────────────────────
public record CreateTodoRequest(string Title, bool Completed, int Nonce);

[ApiController]
[Route("api/[controller]")]
public class TodosController : ControllerBase
{
    private static readonly List<Todo> _todos = new();

    // ── SHA-256 hash helper ───────────────────────────────────────────────────
    private static string ComputeHash(Guid id, string title, bool completed, string previousHash)
    {
        var raw = $"{id}|{title}|{completed}|{previousHash}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(bytes).ToLower();
    }

    // ── PoW validation helper ─────────────────────────────────────────────────
    // A valid nonce produces SHA-256("{title}|{nonce}") whose hex starts with "00".
    private static bool IsValidProofOfWork(string title, int nonce)
    {
        var raw = $"{title}|{nonce}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        var hex = Convert.ToHexString(bytes).ToLower();
        return hex.StartsWith("00");
    }

    // ── Re-compute hashes for a contiguous suffix of _todos ──────────────────
    private static void RelinkChainFrom(int startIndex)
    {
        for (int i = startIndex; i < _todos.Count; i++)
        {
            var t = _todos[i];
            t.PreviousHash = i == 0 ? "0" : _todos[i - 1].Hash;
            t.Hash = ComputeHash(t.Id, t.Title, t.Completed, t.PreviousHash);
        }
    }

    // GET /api/todos
    [HttpGet]
    public IActionResult Get() => Ok(_todos);

    // GET /api/todos/verify
    [HttpGet("verify")]
    public IActionResult Verify()
    {
        string prevHash = "0";
        foreach (var t in _todos)
        {
            string expected = ComputeHash(t.Id, t.Title, t.Completed, prevHash);
            if (t.PreviousHash != prevHash || t.Hash != expected)
                return Conflict(new { valid = false, message = "Chain tampered." });
            prevHash = t.Hash;
        }
        return Ok(new { valid = true, message = "Chain valid." });
    }

    // POST /api/todos
    [HttpPost]
    public IActionResult Create([FromBody] CreateTodoRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.Title))
            return BadRequest(new { error = "Title must not be empty." });

        // Challenge B — PoW validation
        if (!IsValidProofOfWork(input.Title.Trim(), input.Nonce))
            return BadRequest(new { error = "Invalid proof of work. Nonce does not satisfy difficulty target." });

        var previousHash = _todos.LastOrDefault()?.Hash ?? "0";
        var todo = new Todo
        {
            Id = Guid.NewGuid(),
            Title = input.Title.Trim(),
            Completed = input.Completed,
            PreviousHash = previousHash,
        };
        todo.Hash = ComputeHash(todo.Id, todo.Title, todo.Completed, previousHash);

        _todos.Add(todo);
        return CreatedAtAction(nameof(Get), new { id = todo.Id }, todo);
    }

    // PUT /api/todos/{id}  — updates content and relinks the hash chain from this item onward
    [HttpPut("{id:guid}")]
    public IActionResult Update(Guid id, [FromBody] Todo input)
    {
        if (string.IsNullOrWhiteSpace(input.Title))
            return BadRequest(new { error = "Title must not be empty." });

        var todo = _todos.FirstOrDefault(t => t.Id == id);
        if (todo is null)
            return NotFound();

        todo.Title = input.Title.Trim();
        todo.Completed = input.Completed;

        // Relink the chain from this item onward so the ledger stays valid
        RelinkChainFrom(_todos.IndexOf(todo));

        return NoContent();
    }

    // DELETE /api/todos/{id}  — relinks chain after removal
    [HttpDelete("{id:guid}")]
    public IActionResult Delete(Guid id)
    {
        var todo = _todos.FirstOrDefault(t => t.Id == id);
        if (todo is null)
            return NotFound();

        int idx = _todos.IndexOf(todo);
        _todos.Remove(todo);

        // Relink the chain for every item that followed the deleted one
        if (idx < _todos.Count)
            RelinkChainFrom(idx);

        return NoContent();
    }

    // POST /api/todos/tamper/{id}  — DEMO ONLY: mutates a todo's title without
    // relinking the hash chain, simulating an unauthorized out-of-band edit.
    // Call this to trigger the TAMPERED banner on the frontend.
    [HttpPost("tamper/{id:guid}")]
    public IActionResult Tamper(Guid id, [FromBody] string newTitle)
    {
        var todo = _todos.FirstOrDefault(t => t.Id == id);
        if (todo is null)
            return NotFound();

        // Directly mutate without touching Hash/PreviousHash → breaks chain
        todo.Title = newTitle;

        return Ok(new { message = $"Todo '{id}' silently tampered. Chain is now invalid." });
    }
}
