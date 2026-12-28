using Microsoft.AspNetCore.Mvc;
using KnowledgeBase.Domain.Entities;

namespace KnowBase.API.Controllers;

/// <summary>
/// User Management API Controller
/// </summary>
[Route("api/[controller]")]
[ApiController]
public class UserController : ControllerBase
{
    private static readonly List<User> Users =
    [
        new User
        {
            Id = 1,
            Username = "Prabhav",
            Email = "prabhav@test.com",
            PasswordHash = "Password@123"
        },
        new User
        {
            Id = 2,
            Username = "John",
            Email = "john@test.com",
            PasswordHash = "Password@123"
        }
    ];

    [HttpGet]
    public IActionResult GetUsers()
    {
        return Ok(Users);
    }

    [HttpGet("{id}")]
    public IActionResult GetUserById(int id)
    {
        var user = Users.FirstOrDefault(x => x.Id == id);

        if (user is null)
            return NotFound();

        return Ok(user);
    }

    [HttpPost]
    public IActionResult CreateUser(User user)
    {
        Users.Add(user);

        return Ok(new
        {
            Message = "User Created",
            Data = user
        });
    }

    [HttpPut("{id}")]
    public IActionResult UpdateUser(int id, User updatedUser)
    {
        var user = Users.FirstOrDefault(x => x.Id == id);

        if (user is null)
            return NotFound();

        user.Username = updatedUser.Username;
        user.Email = updatedUser.Email;
        user.PasswordHash = updatedUser.PasswordHash;

        return Ok(new
        {
            Message = "User Updated",
            Data = user
        });
    }

    [HttpDelete("{id}")]
    public IActionResult DeleteUser(int id)
    {
        var user = Users.FirstOrDefault(x => x.Id == id);

        if (user is null)
            return NotFound();

        Users.Remove(user);

        return Ok(new
        {
            Message = "User Deleted"
        });
    }
}