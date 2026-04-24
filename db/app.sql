-- named auth queries used by the app

-- name: signup_user_exists
select count(*)
from users
where email = @email;

-- name: signup_create_user
insert into users (first_name, last_name, email, password_hash, profile_image)
values (@first_name, @last_name, @email, @password_hash, @profile_image);

-- name: login_get_user_by_email
select id, first_name, last_name, email, password_hash, profile_image
from users
where email = @email;

-- name: profile_get_user_by_id
select id, first_name, last_name, email, password_hash, profile_image
from users
where id = @user_id;

-- name: profile_email_exists_other
select count(*)
from users
where email = @email and id <> @user_id;

-- name: profile_update_user
update users
set first_name = @first_name,
    last_name = @last_name,
    email = @email,
    profile_image = @profile_image
where id = @user_id;

-- name: match_user_exists
select count(*)
from match_users
where match_id = @match_id and user_id = @user_id;

-- name: match_join_user
insert into match_users (match_id, user_id)
values (@match_id, @user_id);

-- name: match_leave_user
delete from match_users
where match_id = @match_id and user_id = @user_id;

-- name: match_player_cards
select trim(concat(coalesce(u.first_name, ''), ' ', coalesce(u.last_name, ''))), u.profile_image
from match_users mu
join users u on u.id = mu.user_id
where mu.match_id = @match_id
order by u.first_name, u.last_name, u.email;
